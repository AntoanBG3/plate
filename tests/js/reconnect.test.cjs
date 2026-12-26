const assert = require("node:assert/strict");
const { test } = require("node:test");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const wwwroot = path.resolve(__dirname, "../../src/Plate.Web/wwwroot");
const scripts = path.join(wwwroot, "js");
const source = (name) => fs.readFileSync(path.join(scripts, name), "utf8");
const settle = () => new Promise(setImmediate);

// ---- session.js: batching, hedging, backoff, reconnect kick ----

function setItem(id, extra = {}) {
    return {
        clientId: id,
        sessionId: 1,
        sessionExerciseId: 10,
        weightKg: 80,
        reps: 8,
        isWarmup: false,
        completedAt: "2026-12-25T10:00:00.000Z",
        ...extra,
    };
}

function makeBatchHolder(html) {
    // Minimal parser for <div data-batch="..." data-status="..." data-error="...">inner</div>
    const children = [];
    const re = /<div\s+data-batch="([^"]*)"\s+data-status="([^"]*)"(?:\s+data-error="([^"]*)")?>([\s\S]*?)<\/div>/g;
    let match;
    while ((match = re.exec(html)) !== null) {
        const [, batch, status, error, inner] = match;
        children.push({
            dataset: { batch, status, ...(error !== undefined ? { error } : {}) },
            innerHTML: inner,
        });
    }
    return children;
}

function makeRow(clientId) {
    const classes = new Set(["pending", "is-waiting"]);
    const controls = [{ disabled: true }, { disabled: true }];
    let replacedWith = null;
    return {
        dataset: { clientId },
        classList: {
            add: (...s) => s.forEach((x) => classes.add(x)),
            remove: (...s) => s.forEach((x) => classes.delete(x)),
            contains: (s) => classes.has(s),
        },
        hasAttribute: () => false,
        closest: () => null,
        querySelectorAll: () => controls,
        replaceWith: (fresh) => { replacedWith = fresh; },
        get replacedWith() { return replacedWith; },
        get controls() { return controls; },
        get classes() { return classes; },
    };
}

function sessionBrowser(owner = "A", initialQueue = []) {
    let nowMs = 0;
    const store = new Map();
    if (initialQueue.length) store.set(`gym.pendingSets.v2.${owner}`, JSON.stringify(initialQueue));
    const events = {};
    const windowEvents = {};
    const bodyEvents = {};
    const timeouts = [];
    const requests = [];
    const toasts = [];
    const rows = new Map();
    const htmxProcessed = [];
    const status = { hidden: true, textContent: "" };
    const location = { pathname: "/train/sessions/1", href: undefined };

    const context = {
        URLSearchParams, Date, console, AbortController,
        performance: { now: () => nowMs },
        document: {
            visibilityState: "visible",
            documentElement: { dataset: { userId: owner } },
            addEventListener: (name, fn) => (events[name] ??= []).push(fn),
            body: { addEventListener: (name, fn) => (bodyEvents[name] ??= []).push(fn) },
            getElementById: (id) => id === "queue-status" ? status : null,
            querySelector: (selector) => {
                const m = selector.match(/data-client-id="([^"]+)"/);
                return m ? rows.get(m[1]) || null : null;
            },
            createElement: () => {
                let markup = "";
                return {
                    set innerHTML(v) { markup = v; },
                    get innerHTML() { return markup; },
                    get children() { return makeBatchHolder(markup); },
                    get firstElementChild() { return markup ? { markup } : null; },
                };
            },
        },
        navigator: { onLine: true },
        localStorage: {
            getItem: (k) => store.get(k) ?? null,
            setItem: (k, v) => { store.set(k, v); },
            removeItem: (k) => { store.delete(k); },
        },
        setTimeout(fn, ms) {
            const timer = { fn, ms, at: nowMs + ms, cleared: false };
            timeouts.push(timer);
            return timer;
        },
        clearTimeout(timer) {
            if (timer) timer.cleared = true;
        },
        t: (s, ...args) => s.replace(/\{(\d+)\}/g, (_, i) => String(args[Number(i)])),
        window: {
            addEventListener: (name, fn) => (windowEvents[name] ??= []).push(fn),
            gymModule: () => {},
            gymToken: () => "af-token",
            gymToast: (msg) => toasts.push(msg),
            htmx: { process: (el) => htmxProcessed.push(el) },
            location,
        },
        fetch: async (url, options) => {
            requests.push({ url, ...options });
            return { ok: true, status: 200, text: async () => "" };
        },
    };
    vm.createContext(context);
    const run = (file) => vm.runInContext(source(file), context, { filename: file });
    run("queue.js");
    return {
        context, events, windowEvents, bodyEvents, timeouts, requests, toasts, rows, htmxProcessed, status, store, location, run,
        advance(ms) { nowMs += ms; },
        fireActive(ms) {
            const timer = timeouts.find((t) => !t.cleared && (ms === undefined || t.ms === ms));
            assert.ok(timer, `expected active timer${ms !== undefined ? ` of ${ms} ms` : ""}`);
            timer.cleared = true;
            nowMs = Math.max(nowMs, timer.at);
            timer.fn();
            return timer;
        },
        queue() { return JSON.parse(store.get(`gym.pendingSets.v2.${owner}`) || "[]"); },
    };
}

test("queued sets send together in one POST /train/sets/batch and settle mixed 200/400/404 rows", async () => {
    const items = [setItem("set-ok"), setItem("set-bad", { weightKg: -5 }), setItem("set-gone", { sessionExerciseId: 999 })];
    const b = sessionBrowser("A", items);
    items.forEach((item) => b.rows.set(item.clientId, makeRow(item.clientId)));
    let forgotten = 0;
    b.context.window.gymForgetTabs = () => { forgotten++; };
    b.context.fetch = async (url, options) => {
        b.requests.push({ url, ...options });
        return {
            ok: true,
            status: 200,
            text: async () => [
                '<div data-batch="set-ok" data-status="200"><form class="set-row done" data-client-id="set-ok"></form></div>',
                '<div data-batch="set-bad" data-status="400" data-error="Weight must be between 0 and 9999.99 kg."></div>',
                '<div data-batch="set-gone" data-status="404"></div>',
            ].join("\n"),
        };
    };

    b.run("session.js");
    await settle();

    assert.equal(b.requests.length, 1);
    assert.equal(b.requests[0].url, "/train/sets/batch");
    assert.equal(b.requests[0].headers["X-Gym-Queue"], "1");
    assert.ok(forgotten > 0, "tabs kept from before the sets were saved are dropped");
    assert.equal(b.requests[0].headers["X-Gym-User"], "A");
    assert.equal(b.requests[0].body.get("sets[0].clientId"), "set-ok");
    assert.equal(b.requests[0].body.get("sets[1].clientId"), "set-bad");
    assert.equal(b.requests[0].body.get("sets[2].clientId"), "set-gone");
    assert.deepEqual(b.queue(), []);
    assert.match(b.rows.get("set-ok").replacedWith.markup, /set-row done/);
    assert.equal(b.htmxProcessed.length, 1);
    assert.equal(b.rows.get("set-bad").classes.has("pending"), false);
    assert.equal(b.rows.get("set-bad").controls.every((c) => c.disabled === false), true);
    assert.equal(b.rows.get("set-gone").classes.has("pending"), false);
    assert.deepEqual(b.toasts, [
        "Weight must be between 0 and 9999.99 kg.",
        "That set's exercise no longer exists.",
    ]);
    assert.equal(b.timeouts.every((t) => t.cleared), true);
});

test("a set the batch answer leaves out stays queued and is sent again by itself", async () => {
    const items = [setItem("set-ok"), setItem("set-left")];
    const b = sessionBrowser("A", items);
    b.context.fetch = async (url, options) => {
        b.requests.push({ url, ...options });
        return { ok: true, status: 200, text: async () => (b.requests.length === 1 ? '<div data-batch="set-ok" data-status="200"></div>' : "") };
    };
    b.run("session.js");
    await settle();
    assert.deepEqual(b.queue().map((q) => q.clientId), ["set-left"]);

    b.fireActive(1000);
    await settle();
    assert.equal(b.requests[1].url, "/train/sets");
    assert.equal(b.requests[1].body.get("clientId"), "set-left");
    assert.deepEqual(b.queue(), []);
});

test("more than 50 waiting sets drain in batches of 50 without losing any", async () => {
    const items = Array.from({ length: 55 }, (_, i) => setItem(`set-${i}`));
    const b = sessionBrowser("A", items);
    b.context.fetch = async (url, options) => {
        b.requests.push({ url, ...options });
        const ids = [];
        for (let i = 0; options.body.has(`sets[${i}].clientId`); i++) {
            ids.push(options.body.get(`sets[${i}].clientId`));
        }
        return {
            ok: true,
            status: 200,
            text: async () => ids.map((id) => `<div data-batch="${id}" data-status="200"></div>`).join(""),
        };
    };

    b.run("session.js");
    await settle();

    assert.equal(b.requests.length, 2);
    assert.equal(b.requests[0].url, "/train/sets/batch");
    assert.equal(b.requests[1].url, "/train/sets/batch");
    assert.equal(b.requests[0].body.has("sets[49].clientId"), true);
    assert.equal(b.requests[0].body.has("sets[50].clientId"), false);
    assert.equal(b.requests[1].body.get("sets[0].clientId"), "set-50");
    assert.equal(b.requests[1].body.get("sets[4].clientId"), "set-54");
    assert.equal(b.requests[1].body.has("sets[5].clientId"), false);
    assert.deepEqual(b.queue(), []);
});

for (const status of [401, 409]) {
    test(`batched set send handles HTTP ${status} directly without making a redundant /train/sets request`, async () => {
        const b = sessionBrowser("A", [setItem("s1"), setItem("s2")]);
        b.context.fetch = async (url, options) => {
            b.requests.push({ url, ...options });
            return { ok: false, status };
        };

        b.run("session.js");
        await settle();

        assert.equal(b.requests.length, 1, "must not make an extra single-set request after 401/409");
        assert.equal(b.requests[0].url, "/train/sets/batch");
        assert.equal(b.queue().length, 2, "both sets must remain queued");
        if (status === 401) {
            assert.match(b.location.href, /^\/account\/login\?returnUrl=/);
        } else {
            assert.equal(b.toasts.length, 1);
            assert.match(b.toasts[0], /sign-in changed/i);
        }
    });
}

for (const status of [400, 404, 405]) {
    test(`batched set send falls back to single /train/sets for every item on HTTP ${status}`, async () => {
        const b = sessionBrowser("A", [setItem("s1"), setItem("s2"), setItem("s3")]);
        b.context.fetch = async (url, options) => {
            b.requests.push({ url, ...options });
            if (url === "/train/sets/batch") {
                return { ok: false, status, text: async () => "bad batch" };
            }
            const id = options.body.get("clientId");
            if (id === "s1" && status === 400) {
                return { ok: false, status: 400, text: async () => "Enter a valid number." };
            }
            return { ok: true, status: 200, text: async () => "" };
        };

        b.run("session.js");
        await settle();

        assert.deepEqual(b.requests.map((r) => r.url), ["/train/sets/batch", "/train/sets", "/train/sets", "/train/sets"]);
        assert.deepEqual(b.requests.slice(1).map((r) => r.body.get("clientId")), ["s1", "s2", "s3"]);
        assert.deepEqual(b.queue(), []);
    });
}

test("hedged retry wins while first attempt is stalled, aborts only the stalled attempt, and clears all timers", async () => {
    const b = sessionBrowser("A", [setItem("hedged-1")]);
    b.context.fetch = async (url, options) => {
        b.requests.push({ url, ...options });
        if (b.requests.length === 1) {
            return new Promise((_, reject) => {
                options.signal.addEventListener("abort", () => reject(new Error("aborted")), { once: true });
            });
        }
        return { ok: true, status: 200, text: async () => "" };
    };

    b.run("session.js");
    await settle();
    assert.equal(b.requests.length, 1);

    // Hedge fires at 3000 ms.
    b.fireActive(3000);
    await settle();

    assert.equal(b.requests.length, 2);
    assert.equal(b.requests[0].signal.aborted, true, "stalled first attempt is aborted once hedge wins");
    assert.equal(b.requests[1].signal.aborted, false, "winning attempt is not aborted");
    assert.deepEqual(b.queue(), []);
    assert.equal(b.timeouts.every((t) => t.cleared), true);
});

for (const trigger of ["online", "gym:reached", "visibilitychange"]) {
    test(`${trigger} kicks an in-flight request stuck past 1.5 s immediately without waiting for the 3 s hedge`, async () => {
        const b = sessionBrowser("A", [setItem("stuck-1")]);
        b.context.fetch = async (url, options) => {
            b.requests.push({ url, ...options });
            if (b.requests.length === 1) {
                return new Promise((_, reject) => {
                    options.signal.addEventListener("abort", () => reject(new Error("aborted")), { once: true });
                });
            }
            return { ok: true, status: 200, text: async () => "" };
        };

        b.run("session.js");
        await settle();
        assert.equal(b.requests.length, 1);

        b.advance(1600);
        if (trigger === "visibilitychange") {
            b.context.document.visibilityState = "visible";
            b.events.visibilitychange.forEach((fn) => fn());
        } else {
            b.windowEvents[trigger].forEach((fn) => fn());
        }
        await settle();

        assert.equal(b.requests.length, 2);
        assert.equal(b.requests[0].signal.aborted, true);
        assert.equal(b.requests[1].signal.aborted, false);
        assert.deepEqual(b.queue(), []);
        assert.equal(b.timeouts.every((t) => t.cleared), true);
    });
}

test("failed sends back off 1s, 1s, 2s, 4s, 8s, 15s and online resets backoff immediately", async () => {
    const b = sessionBrowser("A", [setItem("backoff-1")]);
    let fail = true;
    b.context.fetch = async (url, options) => {
        b.requests.push({ url, ...options });
        if (fail) throw new TypeError("offline");
        return { ok: true, status: 200, text: async () => "" };
    };

    b.run("session.js");
    await settle();

    const waits = [];
    for (let i = 0; i < 6; i++) {
        const timer = b.timeouts.find((t) => !t.cleared && t.ms !== 1500);
        assert.ok(timer);
        waits.push(timer.ms);
        b.fireActive(timer.ms);
        await settle();
    }
    assert.deepEqual(waits, [1000, 1000, 2000, 4000, 8000, 15000]);

    // online cancels the pending 15 s retry timer and resets backoff to 1 s even if that attempt still fails.
    b.windowEvents.online[0]();
    await settle();
    const afterOnline = b.timeouts.find((t) => !t.cleared && t.ms !== 1500);
    assert.equal(afterOnline?.ms, 1000, "backoff resets to 1 s on reconnect");

    fail = false;
    b.fireActive(1000);
    await settle();
    assert.deepEqual(b.queue(), []);
    assert.equal(b.timeouts.filter((t) => t.ms !== 1500).every((t) => t.cleared), true);
});

// ---- motion.js: window.gymToast.hide ----

test("motion.js exposes window.gymToast.hide which hides the toast and clears its timer", () => {
    const timeouts = [];
    const toastEl = {
        hidden: true,
        dataset: {},
        replaceChildren() {},
        appendChild() {},
        addEventListener() {},
        getAnimations: () => [],
        getBoundingClientRect: () => ({ left: 0, right: 0, top: 0, bottom: 0 }),
    };
    const context = {
        console,
        performance: { now: () => 0 },
        location: { pathname: "/today", search: "" },
        window: {
            matchMedia: () => ({ matches: true }),
            addEventListener() {},
            innerWidth: 390,
            innerHeight: 844,
        },
        document: {
            documentElement: { dataset: {}, classList: { toggle() {}, add() {}, remove() {} } },
            body: { classList: { add() {}, remove() {}, toggle() {} }, addEventListener() {}, style: { setProperty() {}, removeProperty() {} } },
            addEventListener() {},
            getElementById: (id) => (id === "toast" ? toastEl : null),
            querySelector: () => null,
            querySelectorAll: () => [],
            createElement: () => ({ textContent: "", appendChild() {}, addEventListener() {} }),
        },
        getComputedStyle: () => ({ getPropertyValue: () => "" }),
        setTimeout(fn, ms) {
            const timer = { fn, ms, cleared: false };
            timeouts.push(timer);
            return timer;
        },
        clearTimeout(timer) { if (timer) timer.cleared = true; },
        t: (s) => s,
    };
    vm.createContext(context);
    vm.runInContext(source("motion.js"), context, { filename: "motion.js" });

    assert.equal(typeof context.window.gymToast.hide, "function");
    context.window.gymToast("No connection. Trying again…");
    assert.equal(toastEl.hidden, false);
    assert.equal(timeouts.some((t) => !t.cleared), true);

    context.window.gymToast.hide();
    assert.equal(toastEl.hidden, true);
    assert.equal(timeouts.every((t) => t.cleared), true);
});

// ---- nav.js: steady() retries, edge 5xx vs Server-Timing, requestId POST, cleanup ----

function navBrowser() {
    let nowMs = 0;
    const timeouts = [];
    const windowListeners = new Map();
    const dispatched = [];
    const requests = [];
    const toasts = [];
    let toastHides = 0;
    let activeTab = "today";

    const docEvents = {};
    const makeHeaders = (map = {}) => ({
        get: (k) => {
            const key = Object.keys(map).find((x) => x.toLowerCase() === k.toLowerCase());
            return key ? map[key] : null;
        },
        has: (k) => Object.keys(map).some((x) => x.toLowerCase() === k.toLowerCase()),
    });

    const tabs = ["/today", "/train", "/food"].map((href) => ({
        getAttribute: () => href,
        classList: { toggle: (cls, on) => { if (cls === "is-active" && on) activeTab = href.slice(1); } },
        setAttribute() {},
        removeAttribute() {},
    }));

    const root = {
        dataset: { tab: "today", depth: "0", shell: "en:in", userId: "U1", version: "v1" },
        attributes: [],
        hasAttribute: () => false,
        setAttribute() {},
        removeAttribute() {},
        classList: { add() {}, remove() {} },
    };
    const main = { focus() {}, replaceWith() {} };
    const topbar = { replaceWith() {} };
    const shell = { querySelector: (s) => (s === ".topbar" ? topbar : s === "#main" ? main : s === ".tabbar" ? {} : null), replaceWith() {} };
    const overlays = { replaceWith() {} };

    class FakeFormData {
        constructor(form) { this.entries = form.__entries || []; }
        [Symbol.iterator]() { return this.entries[Symbol.iterator](); }
    }
    class FakeHTMLFormElement {
        constructor(action, entries) {
            this.method = "post";
            this.action = action;
            this.enctype = "application/x-www-form-urlencoded";
            this.target = "";
            this.__entries = entries;
            this.classList = { remove() {} };
            this.buttons = [{ disabled: false }];
        }
        hasAttribute() { return false; }
        querySelectorAll() { return this.buttons; }
    }

    const windowObj = {
        fetch: async (url, options) => {
            requests.push({ url: String(url), ...options });
            return {
                ok: true, status: 200, url: String(url), redirected: false,
                headers: makeHeaders({ "Content-Type": "text/html", "Server-Timing": "app;dur=1.0" }),
                text: async () => "<html></html>",
            };
        },
        DOMParser: class {
            parseFromString() {
                return {
                    title: "Next",
                    documentElement: { dataset: { tab: "train", depth: "0", shell: "en:in", userId: "U1", version: "v1" }, attributes: [], hasAttribute: () => false },
                    body: { attributes: [], hasAttribute: () => false },
                    querySelector: (s) => (s === ".app-scale" ? shell : null),
                    querySelectorAll: () => [],
                    getElementById: () => overlays,
                };
            }
        },
        htmx: { process() {} },
        matchMedia: () => ({ matches: true }),
        scrollY: 0,
        scrollTo() {},
        addEventListener(name, fn) {
            if (!windowListeners.has(name)) windowListeners.set(name, new Set());
            windowListeners.get(name).add(fn);
        },
        removeEventListener(name, fn) {
            windowListeners.get(name)?.delete(fn);
        },
        dispatchEvent(ev) { dispatched.push(ev.type); },
        gymToast: Object.assign((msg) => toasts.push(msg), { hide: () => { toastHides++; } }),
    };

    const context = {
        URL, URLSearchParams, Event, CustomEvent, AbortController, console,
        FormData: FakeFormData,
        HTMLFormElement: FakeHTMLFormElement,
        performance: { now: () => nowMs },
        location: { href: "https://plate.test/today", origin: "https://plate.test", pathname: "/today", search: "" },
        history: { scrollRestoration: "auto", state: {}, pushState() {}, replaceState() {} },
        window: windowObj,
        fetch: (...args) => windowObj.fetch(...args),
        DOMParser: windowObj.DOMParser,
        htmx: windowObj.htmx,
        document: {
            documentElement: root,
            body: { attributes: [], hasAttribute: () => false, setAttribute() {}, removeAttribute() {} },
            scripts: [],
            title: "Today",
            head: { appendChild() {} },
            addEventListener: (name, fn) => (docEvents[name] ??= []).push(fn),
            dispatchEvent() {},
            getElementById: (id) => (id === "overlays" ? overlays : id === "main" ? main : null),
            querySelector: (s) => (s === ".app-scale" ? shell : null),
            querySelectorAll: (s) => (s === ".tabbar .tab" ? tabs : []),
        },
        setTimeout(fn, ms) {
            const timer = { fn, ms, at: nowMs + ms, cleared: false };
            timeouts.push(timer);
            return timer;
        },
        clearTimeout(timer) { if (timer) timer.cleared = true; },
        t: (s, ...args) => s.replace(/\{(\d+)\}/g, (_, i) => String(args[Number(i)])),
    };
    vm.createContext(context);
    vm.runInContext(source("nav.js"), context, { filename: "nav.js" });

    return {
        context, windowObj, docEvents, submit: (event) => docEvents.submit.forEach((fn) => fn(event)), timeouts, windowListeners, dispatched, requests, toasts, makeHeaders,
        Form: FakeHTMLFormElement,
        get toastHides() { return toastHides; },
        get activeTab() { return activeTab; },
        onlineListenerCount: () => windowListeners.get("online")?.size ?? 0,
        fireOnline: () => [...(windowListeners.get("online") || [])].forEach((fn) => fn()),
        fireNextTimeout: () => {
            const active = timeouts.filter((t) => !t.cleared && t.ms !== 120);
            assert.ok(active.length > 0, "expected active retry timeout");
            active.sort((a, b) => a.at - b.at);
            const t = active[0];
            t.cleared = true;
            nowMs = Math.max(nowMs, t.at);
            t.fn();
            return t;
        },
    };
}

test("nav.js steady retries GET across network drop and edge 502 without Server-Timing, then hides toast and fires gym:reached", async () => {
    const b = navBrowser();
    let attempt = 0;
    b.windowObj.fetch = async (url, options) => {
        b.requests.push({ url: String(url), ...options });
        attempt++;
        if (attempt === 1) throw new TypeError("offline");
        if (attempt === 2) {
            return { ok: false, status: 502, url: String(url), redirected: false, headers: b.makeHeaders(), text: async () => "Bad Gateway" };
        }
        return {
            ok: true, status: 200, url: String(url), redirected: false,
            headers: b.makeHeaders({ "Content-Type": "text/html", "Server-Timing": "app;dur=2.0" }),
            text: async () => "<html></html>",
        };
    };

    const done = b.windowObj.gymNav("/train");
    await settle();
    assert.deepEqual(b.toasts, ["No connection. Trying again…"]);
    assert.equal(b.onlineListenerCount(), 1);

    // Retry 1 (after 500 ms) gets edge 502 without Server-Timing.
    const t1 = b.fireNextTimeout();
    assert.equal(t1.ms, 500);
    await settle();
    assert.equal(b.requests[1].cache, "no-store");

    // Retry 2 (after 1000 ms) succeeds.
    const t2 = b.fireNextTimeout();
    assert.equal(t2.ms, 1000);
    await done;

    assert.equal(b.requests.length, 3);
    assert.equal(b.toastHides, 1);
    assert.deepEqual(b.dispatched, ["gym:reached"]);
    assert.equal(b.onlineListenerCount(), 0, "online listener must be cleaned up");
    assert.equal(b.timeouts.every((t) => t.cleared), true);
});

test("nav.js steady does NOT retry a 503 response that carries Server-Timing from the app", async () => {
    const b = navBrowser();
    b.windowObj.fetch = async (url, options) => {
        b.requests.push({ url: String(url), ...options });
        return {
            ok: false, status: 503, url: String(url), redirected: false,
            headers: b.makeHeaders({ "Content-Type": "text/html", "Server-Timing": "app;dur=5.0" }),
            text: async () => "<html>app 503</html>",
        };
    };

    await b.windowObj.gymNav("/train");

    assert.equal(b.requests.length, 1, "app 503 with Server-Timing must not be retried");
    assert.deepEqual(b.toasts, []);
    assert.equal(b.context.location.href, "https://plate.test/train", "an answer that came is shown with a full load");
    assert.equal(b.onlineListenerCount(), 0);
});

test("nav.js opens a link that isn't a page with a full load, and stays put only when no answer came", async () => {
    const file = navBrowser();
    file.windowObj.fetch = async (url) => ({
        ok: true, status: 200, url: String(url), redirected: false,
        headers: file.makeHeaders({ "Content-Type": "text/csv", "Server-Timing": "app;dur=5.0" }),
        text: async () => "a,b",
    });
    await file.windowObj.gymNav("/train/file");
    assert.equal(file.context.location.href, "https://plate.test/train/file");
    assert.deepEqual(file.toasts, []);

    const gone = navBrowser();
    gone.windowObj.fetch = async () => { throw new TypeError("offline"); };
    const done = gone.windowObj.gymNav("/train");
    await settle();
    for (let i = 0; i < 40 && gone.onlineListenerCount(); i++) {
        gone.fireNextTimeout();
        await settle();
    }
    await done;
    assert.equal(gone.context.location.href, "https://plate.test/today");
    assert.deepEqual(gone.toasts, ["No connection. Trying again…", "Couldn't load the page."]);
});

test("nav.js opens an admin page with a full load at the first failed fetch, so Cloudflare's login can show", async () => {
    for (const path of ["/admin", "/admin/users"]) {
        const b = navBrowser();
        b.windowObj.fetch = async (url, options) => {
            b.requests.push({ url: String(url), ...options });
            throw new TypeError("cross-origin redirect");
        };
        // As on a phone: the touch starts the fetch, and the click uses it.
        const link = { href: `https://plate.test${path}`, target: "", hasAttribute: () => false, closest: () => null };
        const event = { target: { closest: () => link }, button: 0, defaultPrevented: false, preventDefault() {} };
        b.docEvents.pointerdown.forEach((fn) => fn(event));
        b.docEvents.click.forEach((fn) => fn(event));
        await settle();

        assert.equal(b.requests.length, 1, "asking again can't succeed and runs into the edge's rate limit");
        assert.equal(b.context.location.href, `https://plate.test${path}`);
        assert.deepEqual(b.toasts, []);
        assert.equal(b.onlineListenerCount(), 0);
    }
});

test("nav.js steady retries idempotent POST with requestId and does NOT retry POST without requestId", async () => {
    const b = navBrowser();
    let attempts = 0;
    b.windowObj.fetch = async (url, options) => {
        b.requests.push({ url: String(url), ...options });
        attempts++;
        if (attempts === 1) throw new TypeError("lost ack");
        return {
            ok: true, status: 200, url: "https://plate.test/food", redirected: true,
            headers: b.makeHeaders({ "Content-Type": "text/html", "Server-Timing": "app;dur=3.0" }),
            text: async () => "<html></html>",
        };
    };

    // Form WITH requestId: retried automatically.
    const idempotentForm = new b.Form("https://plate.test/food/quick", [["requestId", "req-1"], ["kcal", "500"]]);
    b.submit({ target: idempotentForm, defaultPrevented: false, preventDefault() {} });
    await settle();
    assert.deepEqual(b.toasts, ["No connection. Saving as soon as it's back…"]);
    b.fireNextTimeout();
    await settle();
    assert.equal(b.requests.length, 2);
    assert.equal(b.requests[0].body.get("requestId"), "req-1");
    assert.equal(b.requests[1].body.get("requestId"), "req-1");
    assert.equal(b.toastHides, 1);
    assert.deepEqual(b.dispatched, ["gym:reached"]);

    // Form WITHOUT requestId: never retried.
    b.requests.length = 0;
    b.toasts.length = 0;
    b.windowObj.fetch = async (url, options) => {
        b.requests.push({ url: String(url), ...options });
        throw new TypeError("lost ack");
    };
    const plainForm = new b.Form("https://plate.test/train/sessions/1/finish", [["notes", "done"]]);
    b.submit({ target: plainForm, defaultPrevented: false, preventDefault() {} });
    await settle();
    assert.equal(b.requests.length, 1, "POST without requestId must not retry");
    assert.deepEqual(b.toasts, ["Couldn't load the page. That change may have been saved. Check before trying again."]);
    assert.equal(b.onlineListenerCount(), 0);
});

test("nav.js steady cleans up listeners and timers when superseded by a newer navigation", async () => {
    const b = navBrowser();
    let rejectFirst;
    let calls = 0;
    b.windowObj.fetch = async (url, options) => {
        b.requests.push({ url: String(url), ...options });
        calls++;
        if (calls === 1) return new Promise((_, reject) => { rejectFirst = reject; });
        return {
            ok: true, status: 200, url: String(url), redirected: false,
            headers: b.makeHeaders({ "Content-Type": "text/html", "Server-Timing": "app;dur=1.0" }),
            text: async () => "<html></html>",
        };
    };

    const first = b.windowObj.gymNav("/train");
    await settle();
    assert.equal(b.onlineListenerCount(), 1);

    await b.windowObj.gymNav("/food");
    rejectFirst(new TypeError("late drop"));
    await first;

    assert.equal(b.onlineListenerCount(), 0);
    assert.equal(b.toasts.length, 0);
    assert.equal(b.timeouts.every((t) => t.cleared), true);
});

// ---- sw.js: navigate fallback on edge 5xx without Server-Timing and 12 s timeout ----

function swHarness(fetchImpl) {
    const timeouts = [];
    const handlers = {};
    const offlineResponse = new Response("offline page", { status: 200 });
    const caches = {
        match: async (key) => (key === "/offline.html" ? offlineResponse.clone() : undefined),
    };
    const self = {
        location: { origin: "https://plate.test" },
        addEventListener: (name, fn) => { handlers[name] = fn; },
        skipWaiting: async () => {},
        clients: { claim: async () => {} },
    };
    const context = {
        self, caches, fetch: fetchImpl, URL, Response, Request, Promise, console,
        setTimeout(fn, ms) {
            const timer = { fn, ms, cleared: false };
            timeouts.push(timer);
            return timer;
        },
        clearTimeout(timer) { if (timer) timer.cleared = true; },
    };
    vm.runInNewContext(fs.readFileSync(path.join(wwwroot, "sw.js"), "utf8"), context, { filename: "sw.js" });
    return {
        timeouts,
        navigate(url = "https://plate.test/today") {
            let responded;
            handlers.fetch({
                request: { method: "GET", mode: "navigate", url },
                respondWith: (p) => { responded = p; },
            });
            return responded;
        },
    };
}

test("sw.js clears the 12 s timeout on normal navigate and passes through app 503 with Server-Timing", async () => {
    const okSw = swHarness(async () => new Response("ok page", { status: 200, headers: { "Server-Timing": "app;dur=1" } }));
    const r1 = await okSw.navigate();
    assert.equal(await r1.text(), "ok page");
    assert.equal(okSw.timeouts.length, 1);
    assert.equal(okSw.timeouts[0].ms, 12000);
    assert.equal(okSw.timeouts[0].cleared, true, "timeout must be cleared once fetch settles");

    const app503Sw = swHarness(async () => new Response("app error", { status: 503, headers: { "Server-Timing": "app;dur=4" } }));
    const r2 = await app503Sw.navigate();
    assert.equal(r2.status, 503);
    assert.equal(await r2.text(), "app error");
    assert.equal(app503Sw.timeouts[0].cleared, true);
});

test("sw.js leaves exports to the browser, so a slow one is never replaced by the offline page", () => {
    const b = swHarness(async () => { throw new TypeError("offline"); });
    assert.equal(b.navigate("https://plate.test/settings/export"), undefined);
    assert.equal(b.navigate("https://plate.test/admin/parses/export?since=2026-12-01"), undefined);
});

test("sw.js serves /offline.html on edge 502 without Server-Timing and on 12 s hang", async () => {
    const edgeSw = swHarness(async () => new Response("Bad Gateway", { status: 502 }));
    const r1 = await edgeSw.navigate();
    assert.equal(await r1.text(), "offline page");
    assert.equal(edgeSw.timeouts[0].cleared, true);

    const hungSw = swHarness(() => new Promise(() => {}));
    const pending = hungSw.navigate();
    assert.equal(hungSw.timeouts.length, 1);
    assert.equal(hungSw.timeouts[0].ms, 12000);
    hungSw.timeouts[0].fn();
    const r2 = await pending;
    assert.equal(await r2.text(), "offline page");
});

// ---- offline.js: /health polling, visibility, online, timeout, reload ----

test("offline.js polls /health while visible, skips while hidden, aborts stalled probes, and reloads on r.ok", async () => {
    const intervals = [];
    const timeouts = [];
    const docEvents = {};
    const winEvents = {};
    const requests = [];
    let reloads = 0;
    let nextResponse = () => ({ ok: false, status: 503 });

    const context = {
        AbortController, console,
        document: {
            cookie: "",
            visibilityState: "hidden",
            title: "Offline · Plate",
            documentElement: { lang: "en", setAttribute() {} },
            addEventListener: (name, fn) => (docEvents[name] ??= []).push(fn),
        },
        window: { addEventListener: (name, fn) => (winEvents[name] ??= []).push(fn) },
        location: { reload: () => { reloads++; } },
        setInterval: (fn, ms) => { intervals.push({ fn, ms }); },
        setTimeout: (fn, ms) => {
            const timer = { fn, ms, cleared: false };
            timeouts.push(timer);
            return timer;
        },
        clearTimeout: (timer) => { if (timer) timer.cleared = true; },
        fetch: (url, options) => {
            requests.push({ url, ...options });
            return Promise.resolve(nextResponse(options));
        },
    };
    vm.createContext(context);
    vm.runInContext(source("offline.js"), context, { filename: "offline.js" });

    assert.equal(intervals.length, 1);
    assert.equal(intervals[0].ms, 3000);

    // Hidden: interval does not poll.
    intervals[0].fn();
    await settle();
    assert.equal(requests.length, 0);

    // Becomes visible: polls immediately, gets 503 -> no reload.
    context.document.visibilityState = "visible";
    docEvents.visibilitychange[0]();
    await settle();
    assert.equal(requests.length, 1);
    assert.equal(requests[0].url, "/health");
    assert.equal(requests[0].cache, "no-store");
    assert.equal(reloads, 0);
    assert.equal(timeouts[0].cleared, true);

    // Stalled /health probe aborts after 3 s and unlocks the next poll.
    nextResponse = (options) => new Promise((_, reject) => {
        options.signal.addEventListener("abort", () => reject(new Error("aborted")), { once: true });
    });
    intervals[0].fn();
    await settle();
    assert.equal(requests.length, 2);
    // Overlapping poll while asking is skipped.
    winEvents.online[0]();
    assert.equal(requests.length, 2);
    const abortTimer = timeouts.find((t) => !t.cleared && t.ms === 3000);
    assert.ok(abortTimer);
    abortTimer.fn();
    await settle();
    assert.equal(requests[1].signal.aborted, true);

    // Back online and healthy -> reloads.
    nextResponse = () => ({ ok: true, status: 200 });
    winEvents.online[0]();
    await settle();
    assert.equal(requests.length, 3);
    assert.equal(reloads, 1);
    assert.equal(timeouts.every((t) => t.cleared), true);
});
