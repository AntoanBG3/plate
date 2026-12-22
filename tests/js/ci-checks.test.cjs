const assert = require("node:assert/strict");
const { test } = require("node:test");
const fs = require("node:fs");
const os = require("node:os");
const path = require("node:path");
const { spawnSync } = require("node:child_process");

// Runs tools/check.sh with stubs for everything it starts. `classes` are the Web test classes `dotnet test --list-tests`
// reports; the first `slow` runs of `sudo timeout` end as a timeout would.
function check(mode, { classes = [], slow = 0 } = {}) {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), "gym-ci-checks-"));
    const bin = path.join(root, "bin");
    const trace = path.join(root, "trace");
    fs.mkdirSync(bin);
    fs.mkdirSync(path.join(root, "tools"));
    fs.copyFileSync(path.resolve(__dirname, "../../tools/check.sh"), path.join(root, "tools/check.sh"));
    const script = `#!/bin/bash
name=$(basename "$0")
echo "$name $*" >> "$TRACE"
case " $* " in *" --list-tests "*) echo "The following Tests are available:"; printf '%s' "$LISTED" ;; esac
if [ "$name" = pgrep ]; then exit 1; fi
if [ "$name $1" = "sudo timeout" ] && [ "$(grep -c '^sudo timeout' "$TRACE")" -le "$SLOW" ]; then exit 124; fi
`;
    for (const name of ["docker", "node", "dotnet", "pwsh", "sudo", "pgrep"]) {
        fs.writeFileSync(path.join(bin, name), script, { mode: 0o755 });
    }
    try {
        const result = spawnSync("/bin/bash", [path.join(root, "tools/check.sh"), mode], {
            env: {
                ...process.env, PATH: bin + path.delimiter + process.env.PATH, TRACE: trace, SLOW: String(slow), CHECK_RESULTS_DIR: "",
                LISTED: classes.flatMap((c) => [`    Plate.Web.Tests.${c}.Saves\n`, `    Plate.Web.Tests.${c}.Reads(name: "a.b")\n`]).join(""),
            },
            encoding: "utf8", timeout: 30000,
        });
        assert.ifError(result.error);
        return { status: result.status, stderr: result.stderr, calls: fs.readFileSync(trace, "utf8").trim().split("\n") };
    } finally {
        fs.rmSync(root, { recursive: true, force: true });
    }
}

const filterOf = (result) => result.calls.find((c) => c.includes(" --filter "))?.split(" --filter ")[1];

test("the two Web halves cover every class exactly once", () => {
    const classes = ["AdminTests", "FoodTests", "FoodTestsMore", "JoinTests", "ZTests"];
    const first = check("--ci-core-web", { classes });
    const second = check("--ci-web-rest", { classes });
    assert.equal(first.status, 0, first.stderr);
    assert.equal(second.status, 0, second.stderr);

    const taken = filterOf(first).split("|");
    assert.deepEqual(taken, ["AdminTests", "FoodTestsMore", "ZTests"].map((c) => `FullyQualifiedName~Plate.Web.Tests.${c}.`));
    // The rest is the exact opposite, so a class the list missed still runs.
    assert.deepEqual(filterOf(second).split("&"), taken.map((term) => term.replace("~", "!~")));
});

test("only the first half's runner runs the JavaScript and Core tests", () => {
    const ran = (result, what) => result.calls.some((c) => c.startsWith(what));
    const first = check("--ci-core-web", { classes: ["AdminTests"] });
    const second = check("--ci-web-rest", { classes: ["AdminTests"] });
    assert.ok(ran(first, "node --test") && ran(first, "dotnet test tests/Plate.Core.Tests"));
    assert.ok(!ran(second, "node --test") && !ran(second, "dotnet test tests/Plate.Core.Tests"));
});

test("an unreadable class list fails the job instead of running everything or nothing", () => {
    for (const mode of ["--ci-core-web", "--ci-web-rest"]) {
        const result = check(mode);
        assert.notEqual(result.status, 0);
        assert.match(result.stderr, /Couldn't list the Web test classes/);
    }
});

test("a slow package mirror is given up on and tried again before the browser tests", () => {
    const result = check("--ci-browser", { slow: 2 });
    assert.equal(result.status, 0, result.stderr);
    assert.equal(result.calls.filter((c) => /^sudo timeout .* install-deps chromium webkit$/.test(c)).length, 3);
    assert.ok(result.calls.some((c) => c.startsWith("dotnet test tests/Plate.E2E.Tests")));
});

test("the browser job fails when the packages never arrive", () => {
    const result = check("--ci-browser", { slow: 3 });
    assert.notEqual(result.status, 0);
    assert.ok(!result.calls.some((c) => c.startsWith("dotnet test")));
});
