// Notifications (SPEC 6.9): sw.js shows them, push.js turns them on for this browser and asks for the rest alert.
const assert = require("node:assert/strict");
const { test } = require("node:test");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const wwwroot = path.resolve(__dirname, "../../src/Plate.Web/wwwroot");
const settle = async () => { for (let i = 0; i < 5; i++) await new Promise(setImmediate); };

// ---- sw.js ----

function worker(windows = []) {
    const handlers = {};
    const shown = [];
    const opened = [];
    const self = {
        location: { origin: "https://plate.test" },
        addEventListener: (name, fn) => { handlers[name] = fn; },
        registration: { showNotification: async (title, options) => { shown.push({ title, ...options }); } },
        clients: { matchAll: async () => windows, openWindow: async (url) => { opened.push(url); } },
    };
    vm.runInNewContext(fs.readFileSync(path.join(wwwroot, "sw.js"), "utf8"), { self, URL, caches: {}, console });
    const run = async (name, event) => {
        const waits = [];
        handlers[name]({ ...event, waitUntil: (p) => waits.push(p) });
        await Promise.all(waits);
    };
    return { shown, opened, run };
}

const win = (url) => ({
    url, focused: 0, went: [],
    async focus() { this.focused++; return this; },
    async navigate(to) { this.went.push(to); },
});

test("a push shows what the server sent, and one that can't be read still shows something", async () => {
    const w = worker();
    await w.run("push", { data: { json: () => ({ title: "Rest over", body: "Next: Squat · 80 kg × 8", url: "/train/sessions/7", tag: "rest" }) } });
    await w.run("push", { data: null });

    assert.equal(w.shown[0].title, "Rest over");
    assert.equal(w.shown[0].body, "Next: Squat · 80 kg × 8");
    assert.equal(w.shown[0].tag, "rest");
    assert.equal(w.shown[0].data.url, "/train/sessions/7");
    assert.equal(w.shown[1].title, "Plate", "Safari ends the permission after a push that shows nothing");
});

test("a tap opens the app, or goes to the open one without reloading a page that is already there", async () => {
    const tap = { notification: { close() {}, data: { url: "/train/sessions/7" } } };

    const closed = worker();
    await closed.run("notificationclick", tap);
    assert.deepEqual(closed.opened, ["https://plate.test/train/sessions/7"]);

    const elsewhere = win("https://plate.test/today");
    await worker([elsewhere]).run("notificationclick", tap);
    assert.equal(elsewhere.focused, 1);
    assert.deepEqual(elsewhere.went, ["https://plate.test/train/sessions/7"]);

    const other = win("https://plate.test/today");
    const there = win("https://plate.test/train/sessions/7");
    await worker([other, there]).run("notificationclick", tap);
    assert.equal(there.focused, 1);
    assert.deepEqual([there.went, other.went, other.focused], [[], [], 0], "what is typed on the open page stays");
});

// ---- push.js ----

function browser({ owner = "A", stored = {}, permission = "granted", subscribed = true, answers = [], stores = {}, platform = "other", installOffered = false, reply = "granted" } = {}) {
    let now = 1_700_000_000_000;
    const local = stores.local || new Map(Object.entries(stored));
    const session = stores.session || new Map();
    const requests = [];
    const listeners = {};
    const modules = {};
    const toasts = [];
    const went = [];
    const storage = (map) => new Proxy({
        getItem: (k) => map.get(k) ?? null,
        setItem: (k, v) => map.set(k, String(v)),
        removeItem: (k) => map.delete(k),
    }, {
        ownKeys: () => [...map.keys()], // Object.keys() of a real storage lists what is stored
        getOwnPropertyDescriptor: (_, k) => map.has(k) ? { value: map.get(k), enumerable: true, configurable: true } : undefined,
    });
    const sub = {
        endpoint: "https://web.push.apple.com/new",
        options: { applicationServerKey: new Uint8Array([1, 2, 3]).buffer },
        toJSON: () => ({ keys: { p256dh: "pub", auth: "sec" } }),
        async unsubscribe() { manager.current = null; },
    };
    const manager = {
        current: subscribed ? sub : null,
        subscribes: [],
        getSubscription: async () => manager.current,
        subscribe: async (options) => { manager.subscribes.push(options); manager.current = sub; return sub; },
    };
    const Notification = { permission, requestPermission: async () => { Notification.permission = reply; return reply; } };
    const document = {
        documentElement: { dataset: { userId: owner } },
        visibilityState: "visible",
        addEventListener: (name, fn) => { (listeners[name] ??= []).push(fn); },
    };
    const context = {
        document,
        Notification,
        navigator: { serviceWorker: { ready: Promise.resolve({ pushManager: manager, getNotifications: async () => [] }) } },
        localStorage: storage(local),
        sessionStorage: storage(session),
        encodeURIComponent, URLSearchParams, Uint8Array, atob, console, AbortSignal,
        Date: class extends Date { static now() { return now; } },
        t: (s) => s,
        fetch: async (url, options) => {
            requests.push({ url, ...Object.fromEntries(options.body), keepalive: options.keepalive === true });
            const answer = answers.length ? answers.shift() : 204;
            if (answer === "offline") throw new TypeError("offline");
            return { ok: answer < 400, status: answer, text: async () => "refused" };
        },
    };
    context.window = {
        PushManager: class {}, Notification,
        gymToken: () => "tok",
        gymModule: (name, fn) => { modules[name] = fn; },
        gymToast: (text) => toasts.push(text),
        gymPlatform: () => platform,
        gymInstallOffered: () => installOffered,
        gymNav: (page) => went.push(page),
    };
    vm.createContext(context);
    vm.runInContext(fs.readFileSync(path.join(wwwroot, "js/push.js"), "utf8"), context, { filename: "push.js" });
    return {
        window: context.window, local, session, requests, listeners, modules, manager, toasts, went, document, Notification,
        now: () => now, advance: (ms) => { now += ms; },
        rests: () => requests.filter((r) => r.url === "/push/rest"),
    };
}

const on = { "plate.push.A": "https://web.push.apple.com/new" };

test("the server is told of this browser once per start, and only for the account that turned it on", async () => {
    const b = browser({ stored: { "plate.push.A": "https://web.push.apple.com/old" } });
    await settle();
    assert.deepEqual(b.requests, [{ url: "/push/subscribe", endpoint: "https://web.push.apple.com/new", p256dh: "pub", auth: "sec", keepalive: false }]);
    assert.equal(b.local.get("plate.push.A"), "https://web.push.apple.com/new", "a changed address is kept");

    const again = browser({ stores: { local: b.local, session: b.session } });
    await settle();
    assert.equal(again.requests.length, 0);

    const other = browser({ owner: "B", stored: on });
    await settle();
    assert.equal(other.requests.length, 0, "another account on the same phone didn't ask for notifications");
});

test("a lost subscription shows as off", async () => {
    const b = browser({ stored: on, subscribed: false });
    await settle();
    assert.equal(b.requests.length, 0);
    assert.equal(b.local.has("plate.push.A"), false);
});

test("logging out sends the address of this browser with the form", () => {
    const b = browser({ stored: on });
    const form = { matches: (s) => s.includes("/account/logout"), elements: { pushEndpoint: { value: "" } } };
    b.listeners.submit.forEach((fn) => fn({ target: form }));
    assert.equal(form.elements.pushEndpoint.value, "https://web.push.apple.com/new");
});

test("logging out, here or everywhere, leaves the switch off for the next sign-in", async () => {
    for (const action of ["/account/logout", "/settings/logout-everywhere"]) {
        const b = browser({ stored: on });
        await settle();
        b.listeners.submit.forEach((fn) => fn({ target: { matches: () => false, elements: {} } }));
        assert.equal(b.local.has("plate.push.A"), true, "any other form changes nothing");
        b.listeners.submit.forEach((fn) => fn({ target: { matches: (s) => s.includes(action), elements: {} } }));
        assert.deepEqual([b.local.has("plate.push.A"), b.session.has("plate.push.checked.A")], [false, false], action);
    }
});

test("signed out by another device, this one is told of again after signing in", async () => {
    const before = browser({ stored: on });
    await settle();
    const stores = { local: before.local, session: before.session };
    const signedOut = browser({ owner: "", stores });
    await settle();
    assert.equal(signedOut.requests.length, 0);
    const back = browser({ stores });
    await settle();
    assert.deepEqual(back.requests.map((r) => r.url), ["/push/subscribe"]);
});

test("a rest is announced with the seconds left, survives locking the phone, and is called off once", async () => {
    const b = browser({ stored: on });
    await settle();
    const next = "Next: Squat · 80 kg × 8";
    b.window.gymRestAlert.set(7, b.now() + 120_000, next);
    await settle();
    b.window.gymRestAlert.set(7, b.now() + 120_000, next);
    await settle();
    assert.deepEqual(b.rests(), [{ url: "/push/rest", endpoint: "https://web.push.apple.com/new", sessionId: "7", seconds: "120", next, keepalive: true }], "the same end isn't sent twice");

    b.window.gymRestAlert.set(7, b.now() + 120_000, "Next: Squat · 82.5 kg × 8"); // typed during the rest, then locked
    await settle();
    assert.deepEqual(b.rests().map((r) => r.next), [next, "Next: Squat · 82.5 kg × 8"], "a changed next set is told");

    b.window.gymRestAlert.clear();
    b.window.gymRestAlert.clear();
    await settle();
    assert.deepEqual(b.rests().map((r) => r.seconds), ["120", "120", "0"]);
});

test("only the last wish is sent when rests change faster than the requests", async () => {
    const b = browser({ stored: on });
    await settle();
    b.window.gymRestAlert.set(7, b.now() + 60_000);
    b.window.gymRestAlert.set(7, b.now() + 90_000);
    b.window.gymRestAlert.clear();
    await settle();
    assert.deepEqual(b.rests().map((r) => r.seconds), ["0"]);
});

test("a rest that couldn't be announced is announced at the next chance", async () => {
    const b = browser({ stored: on });
    await settle();
    const end = b.now() + 60_000;
    b.requests.length = 0;
    const offline = browser({ stored: on, answers: [204, "offline", 204] });
    await settle();
    offline.window.gymRestAlert.set(7, end);
    await settle();
    offline.advance(10_000);
    offline.window.gymRestAlert.set(7, end); // the phone is locked
    await settle();
    assert.deepEqual(offline.rests().map((r) => r.seconds), ["60", "50"]);
});

test("without notifications on this phone a rest asks nothing of the server", async () => {
    for (const b of [browser(), browser({ stored: on, permission: "denied" })]) {
        b.window.gymRestAlert.set(7, b.now() + 60_000);
        b.window.gymRestAlert.clear();
        await settle();
        assert.deepEqual(b.rests(), []);
    }
});

// ---- the card on Today ----

const DISMISSED = "plate.push.card.dismissed.A";

function button() {
    const clicks = [];
    return { disabled: false, addEventListener: (_, fn) => clicks.push(fn), click: () => Promise.all(clicks.map((fn) => fn())) };
}

function showCard(b) {
    const parts = { "[data-push-on]": button(), "[data-push-dismiss]": button() };
    const card = { hidden: true, dataset: { key: "AQID" }, querySelector: (s) => parts[s] };
    b.modules["push-card"](card);
    return { card, on: parts["[data-push-on]"], no: parts["[data-push-dismiss]"] };
}

const fresh = { permission: "default", subscribed: false, platform: "standalone" };

test("the card shows only where notifications can be turned on and aren't", () => {
    const shown = (options) => !showCard(browser({ ...fresh, ...options })).card.hidden;
    assert.equal(shown({}), true, "the installed app");
    assert.equal(shown({ platform: "android" }), true);
    assert.equal(shown({ permission: "granted" }), true, "allowed before, but off since logging out");
    assert.equal(shown({ stored: { "plate.push.card.dismissed.B": "1" } }), true, "another account's Not now");

    assert.equal(shown({ platform: "android", installOffered: true }), false, "one suggestion at a time");
    assert.equal(shown({ platform: "other" }), false, "a computer");
    assert.equal(shown({ platform: "in-app" }), false);
    assert.equal(shown({ permission: "denied" }), false, "it couldn't be turned on");
    assert.equal(shown({ permission: "granted", subscribed: true, stored: on }), false, "on already");
    assert.equal(shown({ stored: { [DISMISSED]: "1" } }), false);
});

test("Turn on subscribes this browser and opens the page with the reminder", async () => {
    const b = browser(fresh);
    const { card, on: turnOn, no } = showCard(b);
    const turning = turnOn.click();
    assert.deepEqual([turnOn.disabled, no.disabled], [true, true], "neither button can be tapped meanwhile");
    await turning;
    assert.deepEqual(b.requests.map((r) => r.url), ["/push/subscribe"]);
    assert.equal(b.local.get("plate.push.A"), "https://web.push.apple.com/new");
    assert.deepEqual([card.hidden, b.went], [true, ["/settings/notifications"]]);
});

test("Not now and a refusal both hide the card for good", async () => {
    for (const [name, options] of [["no", fresh], ["on", { ...fresh, reply: "denied" }], ["on", { ...fresh, reply: "default" }]]) {
        const b = browser(options);
        const shown = showCard(b);
        await shown[name].click();
        assert.deepEqual([shown.card.hidden, b.local.get(DISMISSED), b.went, b.requests], [true, "1", [], []]);
    }
});

test("when the server can't be reached the card stays, to try again", async () => {
    const b = browser({ ...fresh, answers: ["offline"] });
    const { card, on: turnOn, no } = showCard(b);
    await turnOn.click();
    assert.deepEqual([card.hidden, turnOn.disabled || no.disabled, b.local.has(DISMISSED), b.toasts.length], [false, false, false, 1]);
    await turnOn.click();
    assert.deepEqual(b.went, ["/settings/notifications"]);
});
