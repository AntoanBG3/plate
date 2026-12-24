const assert = require("node:assert/strict");
const { test } = require("node:test");
const fs = require("node:fs");
const os = require("node:os");
const path = require("node:path");
const { spawn, spawnSync } = require("node:child_process");

const script = path.resolve(__dirname, "../../tools/one-at-a-time.sh");
const missing = spawnSync("flock", ["--version"]).error ? "flock isn't installed" : false;

function setUp(t) {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), "gym-one-at-a-time-"));
    t.after(() => fs.rmSync(root, { recursive: true, force: true }));
    // These tests run under check.sh, which holds the real lock and says so in the environment.
    const env = { ...process.env, HEAVY_WORK_LOCK: path.join(root, "lock"), LOG: path.join(root, "log") };
    delete env.HEAVY_WORK_LOCKED;
    return { root, env, log: () => fs.readFileSync(env.LOG, "utf8").trim().split("\n") };
}

function start(env, command) {
    const child = spawn("/bin/bash", [script, "bash", "-c", command], { env, stdio: ["ignore", "ignore", "pipe"] });
    let stderr = "";
    child.stderr.on("data", (data) => { stderr += data; });
    return new Promise((resolve) => child.on("close", (status) => resolve({ status, stderr })));
}

test("two runs never overlap, and the second says that it waits", { skip: missing }, async (t) => {
    const { env, log } = setUp(t);
    const first = start(env, 'echo "a starts" >> "$LOG"; sleep 1; echo "a ends" >> "$LOG"');
    while (!fs.existsSync(env.LOG)) await new Promise((resolve) => setTimeout(resolve, 20));
    const second = await start(env, 'echo "b starts" >> "$LOG"');
    assert.equal((await first).status, 0);
    assert.match(second.stderr, /Waiting for another build or test run/);
    assert.deepEqual(log(), ["a starts", "a ends", "b starts"]);
});

test("a run inside a run doesn't wait for itself, and the exit code is the command's", { skip: missing }, async (t) => {
    const { env, log } = setUp(t);
    const result = await start(env, `bash "${script}" bash -c 'echo inner >> "$LOG"; exit 3'`);
    assert.equal(result.status, 3);
    assert.deepEqual(log(), ["inner"]);
});

test("a process left behind doesn't keep the lock", { skip: missing }, async (t) => {
    const { env } = setUp(t);
    await start(env, "sleep 5 > /dev/null 2>&1 &");
    const next = await start(env, "true");
    assert.equal(next.status, 0);
    assert.equal(next.stderr, "");
});
