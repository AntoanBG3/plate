// Superset round-robin and end-of-round rest timer rules in wwwroot/js/session.js (SPEC section 7).
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const { test } = require("node:test");

function loadSupersetHelpers() {
    const src = fs.readFileSync(path.resolve(__dirname, "../../src/Plate.Web/wwwroot/js/session.js"), "utf8");
    const noop = () => {};
    const window = {
        addEventListener: noop,
        gymQueue: () => ({ load: () => [], save: noop, active: () => true, durable: true, headers: () => ({}) }),
        gymModule: noop,
    };
    const document = {
        documentElement: { dataset: { userId: "u1" } },
        body: { addEventListener: noop },
        addEventListener: noop,
        getElementById: () => null,
        querySelector: () => null,
        querySelectorAll: () => [],
        visibilityState: "visible",
    };
    const context = {
        window,
        document,
        navigator: { onLine: true },
        localStorage: { getItem: () => null, setItem: noop, removeItem: noop },
        setTimeout: noop,
        clearTimeout: noop,
        setInterval: () => 0,
        clearInterval: noop,
        requestAnimationFrame: () => 0,
        cancelAnimationFrame: noop,
        t: (s) => s,
        encodeURIComponent,
        URLSearchParams,
        AbortController,
        Date,
        Math,
        Number,
        Array,
        Object,
        Set,
        JSON,
    };
    context.globalThis = context;
    vm.runInNewContext(src, context, { filename: "session.js" });
    return window.gymSuperset;
}

test("nextWorkingIndex alternates round-robin and finishes uneven set counts", () => {
    const { nextWorkingIndex } = loadSupersetHelpers();
    const slots = [
        { logged: 0, planned: 4, rest: 90 },
        { logged: 0, planned: 2, rest: 120 },
    ];
    const picked = [];
    while (true) {
        const idx = nextWorkingIndex(slots);
        if (idx < 0) break;
        picked.push([idx, slots[idx].logged + 1]);
        slots[idx].logged += 1;
    }
    assert.deepEqual(picked, [[0, 1], [1, 1], [0, 2], [1, 2], [0, 3], [0, 4]]);
});

test("restAfterWorkingSet skips mid-round and fires max participant rest at round end", () => {
    const { restAfterWorkingSet } = loadSupersetHelpers();
    // After A1 (B1 still unlogged in round 1) -> no timer.
    assert.equal(restAfterWorkingSet([
        { logged: 1, planned: 3, rest: 90 },
        { logged: 0, planned: 2, rest: 120 },
    ], 0), 0);

    // After B1 (round 1 done) -> max(90, 120) = 120.
    assert.equal(restAfterWorkingSet([
        { logged: 1, planned: 3, rest: 90 },
        { logged: 1, planned: 2, rest: 120 },
    ], 1), 120);

    // After A3 (B only had 2 planned sets, so A finishes alone) -> A's 90 s.
    assert.equal(restAfterWorkingSet([
        { logged: 3, planned: 3, rest: 90 },
        { logged: 2, planned: 2, rest: 120 },
    ], 0), 90);

    // Single exercise always uses its own rest.
    assert.equal(restAfterWorkingSet([{ logged: 1, planned: 3, rest: 75 }], 0), 75);
});
