// Rest timer scheduling and DOM update behaviour in wwwroot/js/session.js (SPEC sections 7 and 8).
const assert = require("node:assert/strict");
const { test } = require("node:test");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const scripts = path.resolve(__dirname, "../../src/Plate.Web/wwwroot/js");
const source = (name) => fs.readFileSync(path.join(scripts, name), "utf8");

function makeClassList() {
    const set = new Set();
    return {
        add(...names) { names.forEach((n) => set.add(n)); },
        remove(...names) { names.forEach((n) => set.delete(n)); },
        contains(name) { return set.has(name); },
        toggle(name, force) {
            const next = force === undefined ? !set.has(name) : !!force;
            if (next) set.add(name);
            else set.delete(name);
            return next;
        },
    };
}

function makeTrackedText(initial = "0:00") {
    let value = initial;
    return {
        writes: 0,
        get textContent() { return value; },
        set textContent(next) {
            this.writes++;
            value = String(next);
        },
    };
}

function makeTrackedRing() {
    let dasharray = "";
    let dashoffset = "";
    const style = {
        dasharrayWrites: 0,
        dashoffsetWrites: 0,
        get strokeDasharray() { return dasharray; },
        set strokeDasharray(v) { this.dasharrayWrites++; dasharray = String(v); },
        get strokeDashoffset() { return dashoffset; },
        set strokeDashoffset(v) { this.dashoffsetWrites++; dashoffset = String(v); },
    };
    return { style };
}

function harness({ reducedMotion = false, initialNow = 1_700_000_000_000 } = {}) {
    let now = initialNow;
    const store = new Map();
    const docListeners = {};
    const timeouts = [];
    const rafs = [];
    let nextTimerId = 1;
    let nextRafId = 1;
    const hiddenSheets = [];
    const alerts = [];
    let beepOscStarts = 0;

    const restTime = makeTrackedText("0:00");
    const bigTime = makeTrackedText("0:00");
    const barRing = makeTrackedRing();
    const bigRing = makeTrackedRing();
    const restLive = makeTrackedText("");
    const flash = { hidden: true };
    const timerEl = {
        id: "rest-timer",
        hidden: true,
        classList: makeClassList(),
        contains(el) { return el === barRing || el === restTime; },
    };
    const restSheetEl = {
        id: "rest-sheet",
        hidden: true,
        inert: false,
        classList: makeClassList(),
    };
    const restSheetPanel = {
        classList: makeClassList(),
    };

    const FakeDate = class extends Date {
        static now() { return now; }
    };

    const audioContext = {
        state: "running",
        currentTime: 0,
        destination: {},
        resume: async () => {},
        createOscillator: () => ({
            frequency: { value: 0 },
            connect() { return this; },
            start() { beepOscStarts++; },
            stop() {},
        }),
        createGain: () => ({
            gain: { setValueAtTime() {}, exponentialRampToValueAtTime() {} },
            connect() { return this; },
        }),
    };

    const modules = {};
    const document = {
        documentElement: { dataset: { userId: "u1" } },
        visibilityState: "visible",
        body: { addEventListener() {} },
        addEventListener(type, fn) { (docListeners[type] ??= []).push(fn); },
        getElementById(id) {
            if (id === "rest-timer") return timerEl;
            if (id === "rest-time") return restTime;
            if (id === "rest-sheet") return restSheetEl;
            if (id === "rest-live") return restLive;
            if (id === "rest-flash") return flash;
            return null;
        },
        querySelector(sel) {
            if (sel === ".rest-sheet") return restSheetPanel;
            return null;
        },
        querySelectorAll(sel) {
            if (sel === "[data-rest-time]") return [bigTime];
            if (sel === "[data-rest-ring]") return [barRing, bigRing];
            return [];
        },
    };

    const window = {
        addEventListener() {},
        gymModule(name, fn) { modules[name] = fn; },
        gymToken: () => "tok",
        gymRestAlert: { set(id, end) { alerts.push([id, end - now]); }, clear() { alerts.push("clear"); } },
        gymSheet: {
            hide(sheet) {
                hiddenSheets.push(sheet);
                if (sheet) {
                    sheet.inert = true;
                    sheet.hidden = true;
                    dispatch("sheet:close");
                }
            },
        },
        AudioContext: function () { return audioContext; },
        matchMedia: (query) => ({
            matches: query === "(prefers-reduced-motion: reduce)" && reducedMotion,
        }),
        location: { pathname: "/train/sessions/7" },
    };

    function dispatch(type, event = {}) {
        (docListeners[type] || []).forEach((fn) => fn(event));
    }

    const context = {
        window,
        document,
        Date: FakeDate,
        encodeURIComponent,
        URLSearchParams,
        AbortController,
        navigator: { onLine: true },
        localStorage: {
            getItem: (k) => store.get(k) ?? null,
            setItem: (k, v) => store.set(k, String(v)),
            removeItem: (k) => store.delete(k),
        },
        MutationObserver: class { observe() {} disconnect() {} },
        setTimeout(fn, ms) {
            const entry = { id: nextTimerId++, fn, ms, at: now + ms, cleared: false, ran: false };
            timeouts.push(entry);
            return entry.id;
        },
        clearTimeout(id) {
            const entry = timeouts.find((t) => t.id === id);
            if (entry) entry.cleared = true;
        },
        setInterval: () => 0,
        clearInterval() {},
        requestAnimationFrame(fn) {
            const entry = { id: nextRafId++, fn, cancelled: false, ran: false };
            rafs.push(entry);
            return entry.id;
        },
        cancelAnimationFrame(id) {
            const entry = rafs.find((r) => r.id === id);
            if (entry) entry.cancelled = true;
        },
        t: (s) => s,
    };
    vm.createContext(context);
    vm.runInContext(source("queue.js"), context, { filename: "queue.js" });
    vm.runInContext(source("session.js"), context, { filename: "session.js" });

    const activeTimeouts = () => timeouts.filter((t) => !t.cleared && !t.ran);
    const activeRafs = () => rafs.filter((r) => !r.cancelled && !r.ran);

    function mountSession(id = 7, active = true, restAlerts = false) {
        return modules.session({ dataset: { sessionId: String(id), active: String(active), restAlerts: String(restAlerts) } });
    }

    function seedRest(seconds, { sessionId = 7, total = seconds, beeped = false } = {}) {
        store.set("gym.restTimer.v2.u1", JSON.stringify({
            sessionId,
            end: now + seconds * 1000,
            total,
            beeped,
            exercise: null,
        }));
    }

    function advanceBy(ms) {
        const target = now + ms;
        while (true) {
            const next = activeTimeouts()
                .filter((t) => t.at <= target)
                .sort((a, b) => a.at - b.at)[0];
            if (!next) break;
            now = next.at;
            next.ran = true;
            next.fn();
        }
        now = target;
    }

    function runFrame(dtMs = 16) {
        now += dtMs;
        const pending = activeRafs();
        pending.forEach((r) => { r.ran = true; });
        pending.forEach((r) => r.fn(now));
        return pending.length;
    }

    function resetWriteCounts() {
        restTime.writes = 0;
        bigTime.writes = 0;
        barRing.style.dasharrayWrites = 0;
        barRing.style.dashoffsetWrites = 0;
        bigRing.style.dasharrayWrites = 0;
        bigRing.style.dashoffsetWrites = 0;
    }

    return {
        store, document, timerEl, restSheetEl, restSheetPanel, restTime, bigTime, barRing, bigRing, restLive, flash,
        timeouts, rafs, hiddenSheets, alerts,
        activeTimeouts, activeRafs,
        dispatch, mountSession, seedRest, advanceBy, runFrame, resetWriteCounts,
        getBeepOscStarts() { return beepOscStarts; },
    };
}

test("docked rest bar updates once per second without requestAnimationFrame", () => {
    const h = harness();
    h.seedRest(120);
    const unmount = h.mountSession();

    assert.equal(h.timerEl.hidden, false);
    assert.equal(h.restTime.textContent, "2:00");
    assert.equal(h.activeRafs().length, 0, "sheet is closed, so no rAF loop should run");

    // Exact multiple of 1000 ms waits a full second (+5 ms margin), not 5 ms.
    const first = h.activeTimeouts();
    assert.equal(first.length, 1);
    assert.equal(first[0].ms, 1005);

    h.resetWriteCounts();
    h.advanceBy(3050);

    assert.equal(h.restTime.textContent, "1:57");
    assert.equal(h.restTime.writes, 3, "bar text writes once per second");
    assert.equal(h.bigTime.writes, 3, "sheet text writes once per second");
    assert.equal(h.barRing.style.dashoffsetWrites, 3, "bar ring updates once per second");
    assert.equal(h.barRing.style.dasharrayWrites, 0, "strokeDasharray is not rewritten once set");
    assert.equal(h.activeRafs().length, 0);
    unmount();
});

test("sub-second remaining time schedules the next wake right after the second boundary", () => {
    const h = harness();
    h.seedRest(5.32, { total: 60 });
    const unmount = h.mountSession();

    assert.equal(h.restTime.textContent, "0:06");
    assert.equal(h.activeTimeouts().length, 1);
    assert.equal(h.activeTimeouts()[0].ms, 325);

    h.advanceBy(325);
    assert.equal(h.restTime.textContent, "0:05");
    assert.equal(h.activeTimeouts().length, 1);
    assert.equal(h.activeTimeouts()[0].ms, 1000);
    unmount();
});

test("opening the rest sheet animates only the big ring at frame rate and skips redundant text and bar-ring writes", () => {
    const h = harness();
    h.seedRest(60);
    const unmount = h.mountSession();

    assert.equal(h.activeTimeouts().length, 1);
    assert.equal(h.activeRafs().length, 0);

    // Open #rest-sheet (mirrors motion.js showSheet).
    h.restSheetEl.hidden = false;
    h.restSheetEl.inert = false;
    h.dispatch("sheet:open");

    assert.equal(h.activeTimeouts().length, 0, "1 Hz timeout is cancelled while sheet animates");
    assert.equal(h.activeRafs().length, 1, "rAF starts for the large ring");

    // Advance 1 frame past 60000 ms (remaining stays 60) then 5 more frames inside the same second.
    h.runFrame(16);
    h.resetWriteCounts();
    for (let i = 0; i < 5; i++) {
        assert.equal(h.runFrame(16), 1);
    }

    assert.equal(h.restTime.writes, 0, "bar text is untouched within a second");
    assert.equal(h.bigTime.writes, 0, "sheet text is untouched within a second");
    assert.equal(h.barRing.style.dashoffsetWrites, 0, "docked bar ring is untouched behind the open sheet");
    assert.equal(h.bigRing.style.dashoffsetWrites, 5, "large sheet ring animates smoothly every frame");

    // Crossing the next second updates text and the bar ring once.
    h.runFrame(950);
    assert.equal(h.restTime.textContent, "0:59");
    assert.equal(h.restTime.writes, 1);
    assert.equal(h.bigTime.writes, 1);
    assert.equal(h.barRing.style.dashoffsetWrites, 1);

    // Closing #rest-sheet stops rAF and returns to 1 Hz timeout.
    h.restSheetEl.inert = true;
    h.dispatch("sheet:close");
    assert.equal(h.activeRafs().length, 0);
    assert.equal(h.activeTimeouts().length, 1);
    unmount();
});

test("another sheet open standalone or stacked over rest-sheet keeps the timer at 1 Hz", () => {
    const h = harness();
    h.seedRest(60);
    const unmount = h.mountSession();

    // Another sheet opens while rest-sheet stays hidden: stay at 1 Hz.
    h.dispatch("sheet:open");
    assert.equal(h.activeRafs().length, 0);
    assert.equal(h.activeTimeouts().length, 1);

    // Open rest-sheet -> rAF starts.
    h.restSheetEl.hidden = false;
    h.restSheetEl.inert = false;
    h.dispatch("sheet:open");
    assert.equal(h.activeRafs().length, 1);

    // Plates sheet opens on top of rest-sheet (motion.js marks rest-sheet inert) -> drop back to 1 Hz.
    h.restSheetEl.inert = true;
    h.dispatch("sheet:open");
    assert.equal(h.activeRafs().length, 0);
    assert.equal(h.activeTimeouts().length, 1);

    // Plates sheet closes, uncovering rest-sheet -> rAF resumes.
    h.restSheetEl.inert = false;
    h.dispatch("sheet:close");
    assert.equal(h.activeRafs().length, 1);
    assert.equal(h.activeTimeouts().length, 0);
    unmount();
});

test("reduced motion keeps even the open rest sheet at once a second", () => {
    const h = harness({ reducedMotion: true });
    h.seedRest(60);
    const unmount = h.mountSession();

    h.restSheetEl.hidden = false;
    h.restSheetEl.inert = false;
    h.dispatch("sheet:open");

    assert.equal(h.activeRafs().length, 0);
    assert.equal(h.activeTimeouts().length, 1);
    unmount();
});

test("the screen flashes once when a rest ends in view", () => {
    const h = harness();
    h.seedRest(2);
    const unmount = h.mountSession();
    h.advanceBy(1900);
    assert.equal(h.flash.hidden, true);
    h.advanceBy(200);
    assert.equal(h.flash.hidden, false);
    h.advanceBy(1250);
    assert.equal(h.flash.hidden, true, "it is over before the timer goes");
    h.advanceBy(10_000);
    assert.equal(h.flash.hidden, true);
    unmount();
});

test("a rest that was skipped, or ended out of view, doesn't flash", () => {
    const skipped = harness();
    skipped.seedRest(2);
    skipped.mountSession();
    skipped.store.delete("gym.restTimer.v2.u1");
    skipped.advanceBy(3000);
    assert.equal(skipped.flash.hidden, true);

    const away = harness();
    away.seedRest(2);
    away.mountSession();
    away.document.visibilityState = "hidden";
    away.advanceBy(3000);
    assert.equal(away.flash.hidden, true);
});

test("backgrounding the tab while rest-sheet is open switches to timeout so the beep still fires at 0:00", () => {
    const h = harness();
    h.seedRest(2);
    const unmount = h.mountSession();

    // Unlock audio via a user click, then seed a 2 s timer and open the sheet.
    h.dispatch("click", { target: { closest: (s) => s.includes("#rest-add") ? {} : null } });
    h.seedRest(2);
    h.restSheetEl.hidden = false;
    h.restSheetEl.inert = false;
    h.dispatch("sheet:open");
    assert.equal(h.activeRafs().length, 1);

    // Tab becomes hidden: rAF stops and timeout takes over.
    h.document.visibilityState = "hidden";
    h.dispatch("visibilitychange");
    assert.equal(h.activeRafs().length, 0);
    assert.equal(h.activeTimeouts().length, 1);

    // Advance 2.1 s in the background: beep fires and announcement is written.
    h.advanceBy(2100);
    assert.equal(h.restTime.textContent, "0:00");
    assert.equal(h.timerEl.classList.contains("done"), true);
    assert.equal(h.restSheetPanel.classList.contains("done"), true);
    assert.equal(h.restLive.textContent, "Rest over");
    assert.equal(h.getBeepOscStarts(), 3, "three-tone beep plays in the background");
    assert.equal(JSON.parse(h.store.get("gym.restTimer.v2.u1")).beeped, true);
    unmount();
});

test("reaching 0:00 with rest-sheet open stops animation frames and auto-hides after 4 seconds", () => {
    const h = harness();
    h.seedRest(1);
    const unmount = h.mountSession();

    h.restSheetEl.hidden = false;
    h.restSheetEl.inert = false;
    h.dispatch("sheet:open");
    assert.equal(h.activeRafs().length, 1);

    // Cross 0:00 via rAF.
    h.runFrame(1010);
    assert.equal(h.restTime.textContent, "0:00");
    assert.equal(h.activeRafs().length, 0, "0:00 linger does not run rAF");
    assert.equal(h.activeTimeouts().length, 2, "the linger and the end of the flash");

    // Advance past the 4-second linger.
    h.advanceBy(4100);
    assert.equal(h.store.has("gym.restTimer.v2.u1"), false);
    assert.equal(h.timerEl.hidden, true);
    assert.equal(h.hiddenSheets.includes(h.restSheetEl), true);
    assert.equal(h.activeRafs().length, 0);
    assert.equal(h.activeTimeouts().length, 0);
    unmount();
});

test("+30 s reschedules to the new boundary, Skip stops immediately, and unmount cleans up", () => {
    const h = harness();
    h.seedRest(5.4, { total: 60 });
    const unmount = h.mountSession();
    assert.equal(h.activeTimeouts()[0].ms, 405);

    // Advance 200 ms and click +30 s -> end moves +30 s, still aligned cleanly to remaining boundary.
    h.advanceBy(200);
    h.dispatch("click", { target: { closest: (s) => s.includes("#rest-add") ? {} : null } });
    assert.equal(h.restTime.textContent, "0:36");
    assert.equal(h.activeTimeouts().length, 1);
    assert.equal(h.activeTimeouts()[0].ms, 205);

    // Skip stops everything and hides timer + sheet.
    h.dispatch("click", { target: { closest: (s) => s.includes("#rest-skip") ? {} : null } });
    assert.equal(h.store.has("gym.restTimer.v2.u1"), false);
    assert.equal(h.timerEl.hidden, true);
    assert.equal(h.activeTimeouts().length, 0);
    assert.equal(h.activeRafs().length, 0);

    // Start again, then unmount (leaving session page): cancels timers and ignores later sheet events.
    h.seedRest(30);
    h.dispatch("visibilitychange"); // visibilityState is visible -> ensures ticking
    assert.equal(h.activeTimeouts().length, 1);
    unmount();
    assert.equal(h.activeTimeouts().length, 0);
    assert.equal(h.activeRafs().length, 0);

    h.restSheetEl.hidden = false;
    h.restSheetEl.inert = false;
    h.dispatch("sheet:open");
    assert.equal(h.activeRafs().length, 0, "sheet events on another page do not restart the timer");
    assert.equal(h.activeTimeouts().length, 0);
});

test("the server is asked for the alert while a rest runs, and called off when it ends in view", () => {
    const h = harness();
    h.seedRest(60);
    const unmount = h.mountSession(7, true, true);
    assert.deepEqual(h.alerts, [[7, 60_000]]);

    h.dispatch("click", { target: { closest: (s) => s.includes("rest-add") ? {} : null } });
    assert.deepEqual(h.alerts.at(-1), [7, 90_000], "+30 s moves the alert");
    h.advanceBy(86_000);
    assert.equal(h.alerts.length, 2);
    h.advanceBy(2_000);
    assert.equal(h.alerts.at(-1), "clear");
    unmount();
});

test("a rest that ends with the phone locked keeps its alert", () => {
    const h = harness();
    h.seedRest(60);
    const unmount = h.mountSession(7, true, true);
    h.document.visibilityState = "hidden";
    h.dispatch("visibilitychange");
    h.advanceBy(61_000);
    assert.ok(h.alerts.length > 0 && !h.alerts.includes("clear"));
    unmount();
});

test("locking the phone in the last seconds asks for the alert again", () => {
    const h = harness();
    h.seedRest(10);
    const unmount = h.mountSession(7, true, true);
    h.advanceBy(8_000);
    assert.equal(h.alerts.at(-1), "clear");
    h.document.visibilityState = "hidden";
    h.dispatch("visibilitychange");
    assert.deepEqual(h.alerts.at(-1), [7, 2_000]);
    unmount();
});

test("with rest alerts off nothing is asked", () => {
    const h = harness();
    h.seedRest(5);
    const unmount = h.mountSession(7, true, false);
    h.advanceBy(6_000);
    assert.deepEqual(h.alerts, []);
    unmount();
});
