const assert = require("node:assert/strict");
const { test } = require("node:test");
const fs = require("node:fs");
const os = require("node:os");
const path = require("node:path");
const { spawnSync } = require("node:child_process");

const repository = path.resolve(__dirname, "../..");
const live = "ghcr.io/antoanbg3/plate:main";

// Runs the deploy with stand-ins for docker, curl and the notifier, in a home folder of its own. `ups` are the exit codes
// of `docker compose up`, first for the deploy and then for the rollback; `sites` the version the site serves after each
// ("" when it doesn't answer); `fail` a docker command that fails; `previous` the running image, "" for none.
function deploy({ ups = [0, 0], sites = ["new", "old"], fail = "", previous = "old-image", expected = "new", newer = false, imageTag = "sha-new" } = {}) {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), "gym-ci-deploy-"));
    const write = (name, text) => {
        fs.mkdirSync(path.dirname(path.join(root, name)), { recursive: true });
        fs.writeFileSync(path.join(root, name), text, { mode: 0o755 });
    };
    fs.mkdirSync(path.join(root, "repo/tools"), { recursive: true });
    fs.mkdirSync(path.join(root, "tmp"));
    fs.copyFileSync(path.join(repository, "tools/ci-deploy.sh"), path.join(root, "repo/tools/ci-deploy.sh"));
    write("repo/tools/prune-predeploy-dumps.sh", 'echo "prune dumps" >> "$TRACE"\n');
    write("repo/docker/docker-compose.yml", "new file");
    write("home/docker/plate/docker/docker-compose.yml", "old file");
    write("bin/docker", `#!/bin/bash
echo "docker $*" >> "$TRACE"
[ -z "$FAIL" ] || [[ "$*" != "$FAIL"* ]] || exit 1
case "$1" in
  login) cat > /dev/null ;;
  inspect) [ -z "$PREVIOUS" ] || if [[ "$*" == *revision* ]]; then echo live-commit; else echo "$PREVIOUS"; fi ;;
  images) for n in 7 6 5 4 3 2 1; do echo "$([ "$2" = rollback/plate-app ] && echo pre-sha || echo sha)-$n"; done; echo main ;;
  ps) echo plate-db ;;
  tag) [ "$3" != "${live}" ] || echo "$2" > "$STATE/live" ;;
  compose)
    n=$(cat "$STATE/ups" 2> /dev/null || echo 0); echo $((n + 1)) > "$STATE/ups"
    echo "up: $(cat docker/docker-compose.yml), $(cat "$STATE/live")" >> "$TRACE"
    codes=($UPS); exit "\${codes[$n]}" ;;
esac
`);
    // The checkout: `newer` says that the live commit already contains the one being deployed.
    write("bin/git", `#!/bin/bash
case "$1" in
  rev-parse) echo this-commit ;;
  merge-base) [ "$*" = "merge-base --is-ancestor HEAD live-commit" ] && [ "$NEWER" = 1 ] ;;
esac
`);
    write("bin/curl", `#!/bin/bash
IFS=, read -ra sites <<< "$SITES"
version=\${sites[$(($(cat "$STATE/ups") - 1))]}
[ -n "$version" ] || exit 22
echo "<html data-version=\\"$version\\">"
`);
    write("bin/sleep", "#!/bin/bash\n");
    write("bin/notify", '#!/bin/bash\necho "notify: $*" >> "$TRACE"\n');
    const trace = path.join(root, "trace");
    try {
        const result = spawnSync("/bin/bash", [path.join(root, "repo/tools/ci-deploy.sh")], {
            env: {
                ...process.env, PATH: path.join(root, "bin") + path.delimiter + process.env.PATH, HOME: path.join(root, "home"),
                TMPDIR: path.join(root, "tmp"), DEPLOY_NOTIFY: path.join(root, "bin/notify"), DEPLOY_WAIT_SECONDS: "0",
                IMAGE_TAG: imageTag, EXPECTED_VERSION: expected, GHCR_USER: "user", GHCR_TOKEN: "secret-token",
                TRACE: trace, STATE: root, NEWER: newer ? "1" : "0", FAIL: fail, PREVIOUS: previous, UPS: ups.join(" "), SITES: sites.join(","),
            },
            encoding: "utf8", timeout: 30000,
        });
        assert.ifError(result.error);
        const calls = fs.readFileSync(trace, "utf8").trim().split("\n");
        assert.doesNotMatch(result.stdout + result.stderr + calls.join("\n"), /secret-token/);
        assert.deepEqual(fs.readdirSync(path.join(root, "tmp")), [], "the registry login is left behind");
        return {
            status: result.status, stderr: result.stderr, calls,
            starts: calls.filter((c) => c.startsWith("up: ")), notes: calls.filter((c) => c.startsWith("notify: ")),
            file: fs.readFileSync(path.join(root, "home/docker/plate/docker/docker-compose.yml"), "utf8"),
        };
    } finally {
        fs.rmSync(root, { recursive: true, force: true });
    }
}

const newStart = "up: new file, ghcr.io/antoanbg3/plate:sha-new";
const oldStart = "up: old file, old-image";
const failed = "notify: failed Plate sha-new --site plate.peychev.uk --commit this-commit --outcome ";
const rolledBack = failed + "Rolled back to the previous version, and the site answers.";

test("a deploy that works keeps the new version, says so and tidies up", () => {
    const result = deploy();
    assert.equal(result.status, 0, result.stderr);
    assert.deepEqual(result.starts, [newStart]);
    assert.equal(result.file, "new file");
    assert.deepEqual(result.notes, ["notify: deployed Plate sha-new --site plate.peychev.uk --commit this-commit"]);
    assert.ok(result.calls.includes("prune dumps"));
    const order = ["docker pull", "docker exec plate-db sh", "docker exec -i plate-db pg_restore", "up: "].map((c) => result.calls.findIndex((l) => l.startsWith(c)));
    assert.deepEqual(order, order.toSorted((a, b) => a - b));
    assert.ok(order[0] >= 0);
});

for (const [name, options] of [
    ["containers that don't start", { ups: [1, 0] }],
    ["a site that doesn't answer", { sites: ["", "old"] }],
    ["a site that still serves another version", { sites: ["old", "old"] }],
    ["an image that can't be tagged", { fail: "tag ghcr.io/antoanbg3/plate:sha-new" }],
]) {
    test(`${name}: back to the previous image and Compose file, with a notification`, () => {
        const result = deploy({ sites: ["new", "old"], ...options, ...(options.fail ? { sites: ["old"] } : {}) });
        assert.notEqual(result.status, 0);
        assert.equal(result.starts.at(-1), oldStart);
        assert.equal(result.file, "old file");
        assert.deepEqual(result.notes, [rolledBack]);
        assert.ok(!result.calls.includes("prune dumps"));
    });
}

for (const [name, options] of [["containers don't start", { ups: [1, 1] }], ["site doesn't answer", { sites: ["", ""] }]]) {
    test(`a rollback whose ${name} is reported as failed`, () => {
        const result = deploy(options);
        assert.notEqual(result.status, 0);
        assert.deepEqual(result.starts, [newStart, oldStart]);
        assert.deepEqual(result.notes, [failed + "The rollback FAILED too. Plate may be down."]);
    });
}

for (const fail of ["login", "pull", "exec plate-db sh", "exec -i plate-db pg_restore"]) {
    test(`a failed docker ${fail} leaves the running version alone and is reported`, () => {
        const result = deploy({ fail });
        assert.notEqual(result.status, 0);
        assert.deepEqual(result.starts, []);
        assert.equal(result.file, "old file");
        assert.deepEqual(result.notes, [failed + "It stopped before the running version was touched."]);
    });
}

test("a first deploy that fails has nothing to go back to and says so", () => {
    const result = deploy({ ups: [1], previous: "" });
    assert.notEqual(result.status, 0);
    assert.deepEqual(result.starts, [newStart]);
    assert.match(result.notes.join(), /no previous image/);
});

test("redeploying a tag accepts any version the site serves, and reports the commit the image was built from", () => {
    const result = deploy({ expected: "", sites: ["whatever"] });
    assert.equal(result.status, 0);
    assert.deepEqual(result.notes, ["notify: deployed Plate sha-new --site plate.peychev.uk --commit live-commit"]);
});

test("a commit older than the live one isn't deployed over it, unless its tag was asked for", () => {
    const late = deploy({ newer: true });
    assert.equal(late.status, 0, late.stderr);
    assert.deepEqual([late.starts, late.notes, late.file], [[], [], "old file"]);
    assert.deepEqual(deploy({ newer: true, expected: "" }).starts, [newStart]);
});

test("a deploy leaves the newest five image tags of each kind, plus the tags from this deploy", () => {
    assert.deepEqual(deploy().calls.filter((c) => c.startsWith("docker rmi")), [
        "docker rmi ghcr.io/antoanbg3/plate:sha-2 ghcr.io/antoanbg3/plate:sha-1",
        "docker rmi rollback/plate-app:pre-sha-2 rollback/plate-app:pre-sha-1",
    ]);
    assert.deepEqual(deploy({ imageTag: "sha-1", expected: "", sites: ["whatever"] }).calls.filter((c) => c.startsWith("docker rmi")), [
        "docker rmi ghcr.io/antoanbg3/plate:sha-2",
        "docker rmi rollback/plate-app:pre-sha-2",
    ]);
    assert.deepEqual(deploy({ sites: ["old", "old"] }).calls.filter((c) => c.startsWith("docker rmi")), []);
});
