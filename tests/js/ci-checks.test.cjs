const assert = require("node:assert/strict");
const { test } = require("node:test");
const fs = require("node:fs");
const os = require("node:os");
const path = require("node:path");
const { spawnSync } = require("node:child_process");

// Runs tools/check.sh with stubs for everything it starts. `classes` are the test classes `dotnet test --list-tests`
// reports for any project; the first `slow` installations of system packages end as a timeout would; `missing` leaves Chromium without a
// library; `fail` is a command that fails; `flaky` are the browser tests that fail in the first run; `cached` puts a system
// package where CI's cache would.
function check(mode, { classes = ["AdminTests", "FoodTests", "JoinTests"], slow = 0, missing = false, fail = "", flaky = [], cached = false } = {}) {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), "gym-ci-checks-"));
    const bin = path.join(root, "bin");
    const trace = path.join(root, "trace");
    const e2e = "tests/Plate.E2E.Tests/Plate.E2E.Tests.csproj";
    const repository = path.resolve(__dirname, "../..");
    const version = fs.readFileSync(path.join(repository, e2e), "utf8").match(/"Microsoft\.Playwright" Version="([^"]+)"/)[1];
    const playwright = path.join(root, "packages/microsoft.playwright", version);
    fs.mkdirSync(bin);
    fs.writeFileSync(trace, "");
    for (const file of ["tools/check.sh", e2e]) {
        fs.mkdirSync(path.dirname(path.join(root, file)), { recursive: true });
        fs.copyFileSync(path.join(repository, file), path.join(root, file));
    }
    fs.mkdirSync(path.join(playwright, ".playwright/node/linux-x64"), { recursive: true });
    fs.writeFileSync(path.join(playwright, ".nupkg.metadata"), "{}");
    if (cached) {
        fs.mkdirSync(path.join(root, ".cache/playwright-packages"), { recursive: true });
        fs.writeFileSync(path.join(root, ".cache/playwright-packages/libenchant.deb"), "");
    }
    const script = `#!/bin/bash
name=$(basename "$0")
echo "$name $*" >> "$TRACE"
case " $* " in *" --list-tests "*)
    [[ "$*" =~ Plate\\.([A-Za-z0-9]+)\\.Tests\\.dll ]]
    echo "The following Tests are available:"; printf '%s' "\${LISTED//PROJECT/\${BASH_REMATCH[1]}}" ;;
esac
if [ "$name" = pgrep ]; then exit 1; fi
if [ "$name" = ldd ] && [ -n "$MISSING" ]; then echo "libnss3.so => not found"; fi
if [ "$name $3" = "sudo --kill-after=15" ] && [ "$(grep -c '^sudo .* install-deps ' "$TRACE")" -le "$SLOW" ]; then exit 124; fi
case "$name $*" in "dotnet test "*"LogFileName=browser.trx --results-directory "*)
    if [ -n "$TRX" ]; then echo "$TRX" > "$6/browser.trx"; exit 1; fi ;;
esac
if [ -n "$FAIL" ]; then case "$name $*" in $FAIL*) echo "$FAIL failed"; exit 1 ;; esac; fi
`;
    for (const name of ["docker", "node", "dotnet", "pwsh", "sudo", "pgrep", "ldd"]) {
        fs.writeFileSync(path.join(bin, name), script, { mode: 0o755 });
    }
    fs.writeFileSync(path.join(playwright, ".playwright/node/linux-x64/node"), script, { mode: 0o755 });
    try {
        const result = spawnSync("/bin/bash", [path.join(root, "tools/check.sh"), ...(mode ? [mode] : [])], {
            env: {
                ...process.env, PATH: bin + path.delimiter + process.env.PATH, TRACE: trace, HEAVY_WORK_LOCKED: "1", SLOW: String(slow), CHECK_RESULTS_DIR: root,
                TRX: flaky.length ? `<TestRun>${flaky.map((t) => `<UnitTestResult testName="${t}" outcome="Failed" />`).join("")}</TestRun>` : "",
                MISSING: missing ? "1" : "", FAIL: fail, HOME: root, NUGET_PACKAGES: path.join(root, "packages"),
                LISTED: classes.flatMap((c) => [`    Plate.PROJECT.Tests.${c}.Saves\n`, `    Plate.PROJECT.Tests.${c}.Reads(name: "a.b")\n`]).join(""),
            },
            encoding: "utf8", timeout: 30000,
        });
        assert.ifError(result.error);
        return { status: result.status, stderr: result.stderr, calls: fs.readFileSync(trace, "utf8").trim().split("\n") };
    } finally {
        fs.rmSync(root, { recursive: true, force: true });
    }
}

const tested = (result) => result.calls.filter((c) => c.startsWith("dotnet test ") && !c.includes(" --list-tests"));
const filterOf = (result) => tested(result).find((c) => c.includes(" --filter "))?.split(" --filter ")[1].split(" -- ")[0];
const withoutPart = (filter) => filter.replace(/^\((.*)\)&DisplayName!?~webkit$/, "$1");
const packages = (result) => result.calls.filter((c) => /^sudo APT_CONFIG=\S+ timeout --kill-after=15 \d+ .* install-deps /.test(c));
const suites = [["web", "Web", 3], ["chromium", "E2E", 3], ["webkit", "E2E", 2]];
const workflow = fs.readFileSync(path.resolve(__dirname, "../../.github/workflows/ci.yml"), "utf8");
const jobs = [...workflow.matchAll(/^ +mode: (--ci-\S+)$/gm)].map((m) => m[1]);

test("the workflow runs every part of every suite once", () => {
    const expected = suites.flatMap(([suite, , parts]) => Array.from({ length: parts }, (_, i) => `--ci-${suite}=${i + 1}/${parts}`));
    assert.deepEqual([...jobs].sort(), ["--ci-fast", ...expected].sort());
});

test("the parts of a suite cover every class exactly once", () => {
    const classes = ["AdminTests", "FoodTests", "FoodTestsMore", "JoinTests", "SyncTests", "TabTests", "ZTests"];
    for (const [suite, project, parts] of suites) {
        const terms = Array.from({ length: parts }, (_, i) => {
            const result = check(`--ci-${suite}=${i + 1}/${parts}`, { classes });
            assert.equal(result.status, 0, result.stderr);
            assert.ok(tested(result).at(-1).startsWith(`dotnet test tests/Plate.${project}.Tests/bin/Release/net10.0/Plate.${project}.Tests.dll `));
            return withoutPart(filterOf(result));
        });
        const taken = terms.slice(0, -1).flatMap((t) => t.split("|"));
        const left = classes.filter((_, i) => (i + 1) % parts !== 0).map((c) => `FullyQualifiedName~Plate.${project}.Tests.${c}.`);
        assert.deepEqual([...taken].sort(), left);
        // The last part is the exact opposite of the others, so a class the list missed still runs.
        assert.deepEqual(terms.at(-1).split("&"), left.map((term) => term.replace("~", "!~")));
    }
});

test("WebKit's jobs take exactly the browser tests that Chromium's leave out", () => {
    for (const mode of jobs.filter((m) => m.startsWith("--ci-chromium"))) {
        assert.match(filterOf(check(mode)), /^\(.*\)&DisplayName!~webkit$/);
    }
    for (const mode of jobs.filter((m) => m.startsWith("--ci-webkit=1/2"))) {
        assert.match(filterOf(check(mode)), /^\(.*\)&DisplayName~webkit$/);
    }
});

test("only the fast job runs the JavaScript and Core tests, and it builds everything with the analyzers", () => {
    for (const mode of jobs) {
        const { calls, status, stderr } = check(mode);
        const fast = mode === "--ci-fast";
        assert.equal(status, 0, stderr);
        assert.equal(calls.some((c) => c.startsWith("node --test")), fast, mode);
        assert.equal(calls.some((c) => c.startsWith("dotnet test tests/Plate.Core.Tests")), fast, mode);
        const builds = calls.filter((c) => c.startsWith("dotnet build "));
        assert.ok(builds.length > 0 && builds.every((c) => c.includes(` -p:RunAnalyzers=${fast} -warnaserror `)), mode);
        // The browser tests' project references all the others.
        assert.equal(fast && !builds.some((c) => c.startsWith("dotnet build tests/Plate.E2E.Tests ")), false);
    }
    assert.ok(check().calls.filter((c) => c.startsWith("dotnet build ")).every((c) => c.includes(" -p:RunAnalyzers=true ")));
});

test("a part that doesn't exist is refused", () => {
    for (const mode of ["--ci-web", "--ci-web=3/2", "--ci-web=0/2", "--ci-web=1/1", "--ci-chromium=1", "--ci-other=1/2", "--ci-fast=1/2"]) {
        assert.equal(check(mode).status, 2, mode);
    }
});

test("an unreadable class list fails the job instead of running everything or nothing", () => {
    for (const [suite, project, parts] of suites) {
        for (const part of [1, parts]) {
            const result = check(`--ci-${suite}=${part}/${parts}`, { classes: [] });
            assert.notEqual(result.status, 0);
            assert.ok(result.stderr.includes(`Couldn't list the ${project} test classes`), result.stderr);
        }
    }
});

test("a browser job runs up to five failed tests once more, in its own browser", () => {
    const name = "Plate.E2E.Tests.SmokeTests.Opens";
    const retried = check("--ci-webkit=1/2", { flaky: [`${name}(browser: &quot;webkit&quot;)`, "Plate.E2E.Tests.SyncTests.Syncs(browser: &quot;webkit&quot;)"] });
    assert.equal(retried.status, 0, retried.stderr);
    assert.equal(tested(retried).length, 2);
    assert.ok(tested(retried)[1].includes(` --filter (FullyQualifiedName=${name}|FullyQualifiedName=Plate.E2E.Tests.SyncTests.Syncs)&(`));
    assert.ok(tested(retried)[1].includes(")&DisplayName~webkit --"));

    const broken = check("--ci-webkit=1/2", { flaky: [1, 2, 3, 4, 5, 6].map((n) => name + n) });
    assert.notEqual(broken.status, 0);
    assert.equal(tested(broken).length, 1);
    assert.match(broken.stderr, /can't be retried/);
});

test("each browser job installs its own browser, and system packages only when something is missing", () => {
    const installed = (result) => result.calls.filter((c) => c.includes(" install --only-shell ")).map((c) => c.split(" ").at(-1));
    const chromium = check("--ci-chromium=1/3");
    assert.deepEqual(installed(chromium), ["chromium"]);
    assert.equal(packages(chromium).length, 0);

    const incomplete = check("--ci-chromium=1/3", { missing: true });
    assert.equal(packages(incomplete).length, 1);
    assert.ok(packages(incomplete)[0].endsWith(" install-deps chromium"));

    const webkit = check("--ci-webkit=1/2");
    assert.deepEqual(installed(webkit), ["webkit"]);
    assert.equal(packages(webkit).length, 1);
    assert.ok(packages(webkit)[0].endsWith(" install-deps webkit"));
});

test("cached system packages are used without a download, unless they don't fit the image any more", () => {
    const offline = (result) => result.calls.filter((c) => /^sudo APT_CONFIG=\S+ apt-get install .* --no-download \S+libenchant\.deb$/.test(c));
    const cached = check("--ci-webkit=1/2", { cached: true });
    assert.equal(cached.status, 0, cached.stderr);
    assert.equal(offline(cached).length, 1);
    assert.equal(packages(cached).length, 0);

    // apt refuses them, or something is still missing after they are installed.
    for (const fail of ["sudo APT_CONFIG=* apt-get", "node * install-deps --dry-run"]) {
        const stale = check("--ci-webkit=1/2", { cached: true, fail });
        assert.equal(stale.status, 0, stale.stderr);
        assert.equal(packages(stale).length, 1, fail);
        assert.equal(tested(stale).length, 1, fail);
    }
});

test("a slow package mirror is given up on and tried again before the browser tests", () => {
    const result = check("--ci-webkit=1/2", { slow: 2 });
    assert.equal(result.status, 0, result.stderr);
    assert.equal(packages(result).length, 3);
    assert.equal(tested(result).length, 1);
});

test("a browser job fails when its packages never arrive", () => {
    const result = check("--ci-webkit=1/2", { slow: 3 });
    assert.notEqual(result.status, 0);
    assert.equal(tested(result).length, 0);
    assert.match(result.stderr, /try 3 of 3/);
});

test("a download that fails in the background fails the job and says why", () => {
    for (const mode of ["--ci-web=1/2", "--ci-chromium=1/3", "--ci-webkit=1/2"]) {
        const result = check(mode, { fail: "docker pull" });
        assert.notEqual(result.status, 0, mode);
        assert.equal(tested(result).length, 0, mode);
        assert.match(result.stderr, /docker pull failed/, mode);
    }
});

test("without arguments every project is tested in full, and nothing is downloaded or retried", () => {
    const result = check();
    assert.equal(result.status, 0, result.stderr);
    assert.deepEqual(tested(result).map((c) => c.match(/Plate\.(\w+)\.Tests\.dll/)[1]), ["Core", "Web", "E2E"]);
    assert.equal(filterOf(result), undefined);
    assert.ok(result.calls.some((c) => c.startsWith("node --test")));
    assert.ok(!result.calls.some((c) => /^(sudo|pwsh|docker pull) /.test(c)));

    const failed = check(undefined, { fail: "dotnet test tests/Plate.E2E.Tests" });
    assert.notEqual(failed.status, 0);
    assert.equal(tested(failed).length, 3);
});
