const assert = require("node:assert/strict");
const { test } = require("node:test");
const fs = require("node:fs");
const os = require("node:os");
const path = require("node:path");
const { spawn, spawnSync } = require("node:child_process");

const script = path.resolve(__dirname, "../../tools/one-at-a-time.sh");
const missing = spawnSync("flock", ["--version"]).error ? "flock isn't installed" : false;
const options = { skip: missing, timeout: 60_000 };

function setUp(t) {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), "gym-one-at-a-time-"));
    const env = {
        ...process.env, HEAVY_WORK_LOCK: path.join(root, "lock"), LOG: path.join(root, "log"), RELEASE: path.join(root, "release"),
    };
    // These tests run under check.sh, which holds the real lock and says so in the environment.
    delete env.HEAVY_WORK_LOCKED;
    const running = [];
    t.after(() => {
        for (const child of running) try { process.kill(-child.pid, "SIGKILL"); } catch { /* it has ended */ }
        fs.rmSync(root, { recursive: true, force: true });
    });

    // Every run gets a process group of its own, as in a terminal.
    const start = (command, extra = {}) => {
        const child = spawn("/bin/bash", [script, "bash", "-c", command], { env: { ...env, ...extra }, stdio: ["ignore", "ignore", "pipe"], detached: true });
        running.push(child);
        const run = { pid: child.pid, stderr: "", ended: false };
        child.stderr.on("data", (data) => { run.stderr += data; });
        run.exit = new Promise((resolve) => child.on("exit", (code, signal) => { run.ended = true; resolve(code ?? signal); }));
        return run;
    };
    const log = () => (fs.existsSync(env.LOG) ? fs.readFileSync(env.LOG, "utf8").trim().split("\n") : []);
    return { root, env, start, log, release: () => fs.writeFileSync(env.RELEASE, "") };
}

async function until(condition, what, run) {
    for (const deadline = Date.now() + 20_000; !condition();) {
        assert.ok(!run?.ended, `the run ended before ${what}: ${run?.stderr}`);
        assert.ok(Date.now() < deadline, `timed out before ${what}`);
        await new Promise((resolve) => setTimeout(resolve, 20));
    }
}

const untilReleased = 'while [ ! -f "$RELEASE" ]; do sleep 0.05; done';

test("two runs never overlap, and the second says that it waits", options, async (t) => {
    const { start, log, release } = setUp(t);
    const first = start(`echo "a starts" >> "$LOG"; ${untilReleased}; echo "a ends" >> "$LOG"`);
    await until(() => log().length === 1, "the first run started", first);
    const second = start('echo "b starts" >> "$LOG"');
    await until(() => /Waiting for another build or test run/.test(second.stderr), "the second run waited", second);
    release();
    assert.equal(await first.exit, 0);
    assert.equal(await second.exit, 0);
    assert.deepEqual(log(), ["a starts", "a ends", "b starts"]);
});

test("a run inside a run doesn't wait for itself, and the exit code is the command's", options, async (t) => {
    const { start, log } = setUp(t);
    assert.equal(await start(`bash "${script}" bash -c 'echo inner >> "$LOG"; exit 3'`).exit, 3);
    assert.deepEqual(log(), ["inner"]);
});

test("a process left behind doesn't keep the lock", options, async (t) => {
    const { start } = setUp(t);
    await start("sleep 30 > /dev/null 2>&1 &").exit;
    const next = start("true");
    assert.equal(await next.exit, 0);
    assert.equal(next.stderr, "");
});

// Like check.sh, the command ends at once on TERM, while what it started takes a second to clean up.
const slowToStop = `bash -c '
    trap "trap \\"\\" TERM INT; echo cleaning >> \\"$LOG\\"; sleep 1; echo cleaned >> \\"$LOG\\"; exit" TERM INT
    echo started >> "$LOG"
    while true; do sleep 0.05; done'; true`;

for (const [name, stop] of [
    ["stopping only the script", (run) => process.kill(run.pid, "SIGTERM")],
    ["stopping the script's whole process group", (run) => process.kill(-run.pid, "SIGTERM")],
    ["Ctrl-C", (run) => process.kill(-run.pid, "SIGINT")],
    ["stopping twice", async (run, log) => {
        process.kill(run.pid, "SIGTERM");
        await until(() => log().includes("cleaning"), "it cleaned up", run);
        await new Promise((resolve) => setTimeout(resolve, 300));
        process.kill(run.pid, "SIGTERM");
    }],
    ...["SIGTERM", "SIGINT"].map((again) => [`stopping the whole process group, and then ${again} to all of it,`, async (run, log) => {
        process.kill(-run.pid, "SIGTERM");
        await until(() => log().includes("cleaning"), "it cleaned up", run);
        await new Promise((resolve) => setTimeout(resolve, 300));
        process.kill(-run.pid, again);
    }]),
]) {
    test(`${name} stops everything it started, and the lock is held until that has ended`, options, async (t) => {
        const { start, log } = setUp(t);
        const first = start(slowToStop);
        await until(() => log().length === 1, "the first run started", first);
        const second = start('echo "b starts" >> "$LOG"');
        await until(() => second.stderr !== "", "the second run waited", second);
        await stop(first, log);
        await first.exit;
        assert.equal(await second.exit, 0);
        assert.deepEqual(log(), ["started", "cleaning", "cleaned", "b starts"]);
    });
}

test("a run stopped while it waits never starts, and doesn't keep the lock", options, async (t) => {
    const { start, log, release } = setUp(t);
    const first = start(`echo "a starts" >> "$LOG"; ${untilReleased}`);
    await until(() => log().length === 1, "the first run started", first);
    const second = start('echo "b starts" >> "$LOG"');
    await until(() => second.stderr !== "", "the second run waited", second);
    process.kill(second.pid, "SIGTERM");
    assert.equal(await second.exit, 143);
    release();
    assert.equal(await first.exit, 0);
    const third = start("true");
    assert.equal(await third.exit, 0);
    assert.equal(third.stderr, "");
    assert.deepEqual(log(), ["a starts"]);
});

test("a signal in the first moment of a run stops it too", options, async (t) => {
    const { start } = setUp(t);
    for (let delay = 0; delay < 40; delay += 2) {
        const run = start("sleep 30");
        await new Promise((resolve) => setTimeout(resolve, delay));
        process.kill(run.pid, "SIGTERM");
        assert.ok([143, "SIGTERM"].includes(await run.exit));
    }
    const next = start("true");
    assert.equal(await next.exit, 0);
    assert.equal(next.stderr, "");
});

test("without a setting, the lock is in the user's cache folder", options, async (t) => {
    const { root, start } = setUp(t);
    assert.equal(await start("true", { HEAVY_WORK_LOCK: "", XDG_CACHE_HOME: "", HOME: root }).exit, 0);
    assert.ok(fs.existsSync(path.join(root, ".cache/heavy-work.lock")));
});
