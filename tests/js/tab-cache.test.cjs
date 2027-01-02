const assert = require("node:assert/strict");
const { test } = require("node:test");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const NAV_SOURCE = fs.readFileSync(path.resolve(__dirname, "../../src/Plate.Web/wwwroot/js/nav.js"), "utf8");
const ORIGIN = "https://plate.test";
const settle = () => new Promise(setImmediate);

function deferred() {
    let resolve, reject;
    const promise = new Promise((done, fail) => { resolve = done; reject = fail; });
    return { promise, resolve, reject };
}

function pageHtml({
    userId = "u1",
    shell = "en-in",
    version = "v1",
    tab = "today",
    depth = 0,
    page = "",
    title = "Plate",
    token = "CfDJ8-token-default",
    main = "<p>hello</p>",
    overlays = "",
    hasTabbar = true,
} = {}) {
    const htmlAttrs = [
        `lang="en"`,
        `data-user-id="${userId}"`,
        `data-version="${version}"`,
        `data-tab="${tab}"`,
        `data-depth="${depth}"`,
        `data-page="${page}"`,
        `data-shell="${shell}"`,
    ].join(" ");
    const tabbar = hasTabbar
        ? `<nav class="tabbar"><a class="tab" href="/today"></a><a class="tab" href="/train"></a><a class="tab" href="/food"></a><a class="tab" href="/progress"></a><a class="tab" href="/settings"></a></nav>`
        : "";
    const appScale = `<div class="app-scale"><header class="topbar">${title}</header><main class="page" id="main" tabindex="-1">${main}</main>${tabbar}</div>`;
    return `<!DOCTYPE html><html ${htmlAttrs}><head><title>${title}</title></head><body hx-headers='{"RequestVerificationToken": "${token}"}'>${appScale}<div id="overlays">${overlays}</div></body></html>`;
}

function responseOf(url, body, { status = 200, contentType = "text/html; charset=utf-8", redirected = false } = {}) {
    const fullUrl = new URL(url, ORIGIN).href;
    return {
        ok: status >= 200 && status < 300,
        status,
        redirected,
        url: fullUrl,
        headers: { get: (name) => (name.toLowerCase() === "content-type" ? contentType : null) },
        text: async () => body,
    };
}

function parseTagAttrs(tag) {
    const attrs = new Map();
    const re = /([a-zA-Z0-9:-]+)(?:=(?:"([^"]*)"|'([^']*)'))?/g;
    let m;
    while ((m = re.exec(tag)) !== null) {
        attrs.set(m[1], m[2] ?? m[3] ?? "");
    }
    return attrs;
}

function makeAttrElement(initialAttrs = new Map(), html = "") {
    const attrs = new Map(initialAttrs);
    const dataset = new Proxy({}, {
        get(_, prop) {
            if (typeof prop !== "string") return undefined;
            const attr = "data-" + prop.replace(/[A-Z]/g, (c) => "-" + c.toLowerCase());
            return attrs.has(attr) ? attrs.get(attr) : undefined;
        },
        set(_, prop, value) {
            const attr = "data-" + prop.replace(/[A-Z]/g, (c) => "-" + c.toLowerCase());
            attrs.set(attr, String(value));
            return true;
        },
        deleteProperty(_, prop) {
            const attr = "data-" + prop.replace(/[A-Z]/g, (c) => "-" + c.toLowerCase());
            attrs.delete(attr);
            return true;
        },
    });
    const classes = new Set((attrs.get("class") || "").split(/\s+/).filter(Boolean));
    return {
        html,
        dataset,
        classList: {
            add: (...xs) => xs.forEach((x) => classes.add(x)),
            remove: (...xs) => xs.forEach((x) => classes.delete(x)),
            toggle: (x, on) => (on ? classes.add(x) : classes.delete(x)),
            contains: (x) => classes.has(x),
        },
        get attributes() {
            return Array.from(attrs.entries(), ([name, value]) => ({ name, value }));
        },
        hasAttribute: (name) => attrs.has(name),
        getAttribute: (name) => (attrs.has(name) ? attrs.get(name) : null),
        setAttribute: (name, value) => attrs.set(name, String(value)),
        removeAttribute: (name) => attrs.delete(name),
        focus() {},
        getClientRects: () => [],
    };
}

function parseHtml(html) {
    const htmlOpen = (html.match(/<html\b([^>]*)>/i) || ["", ""])[1];
    const bodyOpen = (html.match(/<body\b([^>]*)>/i) || ["", ""])[1];
    const title = (html.match(/<title>([^<]*)<\/title>/i) || ["", ""])[1];
    const topbarMatch = html.match(/<header class="topbar"[^>]*>([\s\S]*?)<\/header>/i);
    const mainMatch = html.match(/<main\b[^>]*id="main"[^>]*>([\s\S]*?)<\/main>/i);
    const overlaysMatch = html.match(/<div id="overlays"[^>]*>([\s\S]*?)<\/div>/i);
    const hasAppScale = /<div class="app-scale">/i.test(html);
    const hasTabbar = /<nav class="tabbar">/i.test(html);

    const documentElement = makeAttrElement(parseTagAttrs(htmlOpen), html);
    const body = makeAttrElement(parseTagAttrs(bodyOpen), html);
    const topbar = topbarMatch ? makeAttrElement(new Map([["class", "topbar"]]), topbarMatch[1]) : null;
    const main = mainMatch ? makeAttrElement(new Map([["id", "main"]]), mainMatch[1]) : null;
    const overlays = overlaysMatch ? makeAttrElement(new Map([["id", "overlays"]]), overlaysMatch[1]) : null;

    const matchSingle = (sel) => {
        const s = sel.trim();
        if (s === ".app-scale") {
            if (!hasAppScale) return null;
            return {
                html,
                querySelector(sub) {
                    if (sub === ".tabbar") return hasTabbar ? {} : null;
                    if (sub === ".topbar") return topbar;
                    if (sub === "#main") return main;
                    return null;
                },
            };
        }
        if (s === "[data-undo-url]") return /\bdata-undo-url=/i.test(html) ? {} : null;
        if (s === "[data-scroll-to]") return /\bdata-scroll-to=/i.test(html) ? {} : null;
        if (s === ".banner.is-success") return /class="[^"]*\bbanner\b[^"]*\bis-success\b[^"]*"/i.test(html) ? {} : null;
        if (s === ".banner.is-error") return /class="[^"]*\bbanner\b[^"]*\bis-error\b[^"]*"/i.test(html) ? {} : null;
        if (s === ".banner.is-info") return /class="[^"]*\bbanner\b[^"]*\bis-info\b[^"]*"/i.test(html) ? {} : null;
        if (s === "[data-saved-review]") {
            const m = html.match(/\bdata-saved-review="([^"]*)"/i);
            return m ? { dataset: { savedReview: m[1] } } : null;
        }
        return null;
    };

    return {
        raw: html,
        title,
        documentElement,
        body,
        getElementById(id) {
            if (id === "overlays") return overlays;
            if (id === "main") return main;
            return null;
        },
        querySelector(selector) {
            for (const part of selector.split(",")) {
                const hit = matchSingle(part);
                if (hit) return hit;
            }
            return null;
        },
        querySelectorAll() {
            return [];
        },
    };
}

function createApp({
    initialUrl = "/today",
    userId = "u1",
    shell = "en-in",
    version = "v1",
    tab = "today",
    depth = 0,
    fetchHandler,
} = {}) {
    let now = 1000;
    let currentUrl = new URL(initialUrl, ORIGIN);
    const fullLoads = [];
    const pushStates = [];
    const toasts = [];
    const pageEvents = [];
    const transitions = [];
    const requests = [];
    const docListeners = new Map();
    const winListeners = new Map();

    let dirty = false;
    let sheetOpen = false;
    let selecting = false;
    let fields = [];
    let activeElement = null;
    let currentMain = makeAttrElement(new Map([["id", "main"]]), "<p>initial</p>");
    let currentTopbar = makeAttrElement(new Map([["class", "topbar"]]), "Today");
    let currentOverlays = makeAttrElement(new Map([["id", "overlays"]]), "");
    const tabs = ["/today", "/train", "/food", "/progress", "/settings"].map((href) => {
        const el = makeAttrElement(new Map([["href", href], ["class", href === initialUrl ? "tab is-active" : "tab"]]));
        return el;
    });

    const makeShell = (hasTabbar = true) => {
        const shellEl = {
            querySelector(sel) {
                if (sel === ".tabbar") return hasTabbar ? {} : null;
                if (sel === ".topbar") return currentTopbar;
                if (sel === "#main") return currentMain;
                return null;
            },
            replaceWith(next) {
                currentTopbar = next.querySelector(".topbar");
                currentMain = next.querySelector("#main");
            },
        };
        return shellEl;
    };
    let currentShell = makeShell(true);

    const wrapReplace = (setter, el) => {
        el.replaceWith = (next) => {
            setter(next);
            wrapReplace(setter, next);
        };
        return el;
    };
    wrapReplace((v) => { currentTopbar = v; }, currentTopbar);
    wrapReplace((v) => { currentMain = v; }, currentMain);
    wrapReplace((v) => { currentOverlays = v; }, currentOverlays);

    const root = makeAttrElement(new Map([
        ["data-user-id", userId],
        ["data-shell", shell],
        ["data-version", version],
        ["data-tab", tab],
        ["data-depth", String(depth)],
        ["data-page", ""],
    ]));
    const body = makeAttrElement(new Map());

    const locationObj = {
        get href() { return currentUrl.href; },
        set href(val) {
            const next = new URL(val, ORIGIN);
            fullLoads.push(next.href);
            currentUrl = next;
        },
        get origin() { return currentUrl.origin; },
        get pathname() { return currentUrl.pathname; },
        get search() { return currentUrl.search; },
        get hash() { return currentUrl.hash; },
    };

    const historyObj = {
        scrollRestoration: "auto",
        state: null,
        pushState(state, _title, url) {
            this.state = state;
            if (url) currentUrl = new URL(url, ORIGIN);
            pushStates.push(currentUrl.href);
        },
        replaceState(state, _title, url) {
            this.state = state;
            if (url) currentUrl = new URL(url, ORIGIN);
        },
    };

    const addListener = (map, name, fn) => {
        if (!map.has(name)) map.set(name, []);
        map.get(name).push(fn);
    };

    const documentObj = {
        documentElement: root,
        body,
        title: "Today",
        scripts: [],
        head: { appendChild() {} },
        addEventListener: (name, fn) => addListener(docListeners, name, fn),
        dispatchEvent(event) {
            if (event.type === "gym:page") {
                pageEvents.push({ url: currentUrl.href, main: currentMain.html, nav: event.detail?.nav });
            }
            for (const fn of docListeners.get(event.type) || []) fn(event);
        },
        getElementById(id) {
            if (id === "main") return currentMain;
            if (id === "overlays") return currentOverlays;
            return null;
        },
        querySelector(sel) {
            if (sel === ".app-scale") return currentShell;
            if (sel === "#main [data-scroll-to]") return null;
            if (sel === "#main [autofocus]") return null;
            if (sel === ".food-day.selecting") return selecting ? {} : null;
            if (sel === ".is-dirty") return dirty ? {} : null;
            if (sel === ".is-dirty, .is-saving") return dirty ? {} : null;
            if (sel === ".is-dirty, .sheet:not([hidden])") return (dirty || sheetOpen) ? {} : null;
            return null;
        },
        querySelectorAll(sel) {
            if (sel === ".tabbar .tab") return tabs;
            if (sel === "#main input, #main textarea") return fields;
            return [];
        },
        get activeElement() { return activeElement; },
        startViewTransition(fn) {
            transitions.push(root.dataset.nav || "");
            fn();
            return {
                ready: Promise.resolve(),
                finished: Promise.resolve(),
                updateCallbackDone: Promise.resolve(),
                skipTransition() {},
            };
        },
    };

    class FakeDOMParser {
        parseFromString(text) {
            const parsed = parseHtml(text);
            const t = parsed.querySelector(".app-scale")?.querySelector(".topbar");
            const m = parsed.querySelector(".app-scale")?.querySelector("#main");
            const o = parsed.getElementById("overlays");
            if (t) wrapReplace((v) => { currentTopbar = v; }, t);
            if (m) wrapReplace((v) => { currentMain = v; }, m);
            if (o) wrapReplace((v) => { currentOverlays = v; }, o);
            return parsed;
        }
    }

    const fetchFn = (url, init) => {
        const u = new URL(url instanceof URL ? url.href : url, ORIGIN);
        requests.push({ url: u.href, method: init?.method || "GET", init });
        return fetchHandler(u, init, requests.length);
    };

    const timers = [];
    const windowEvents = [];
    const windowObj = {
        fetch: fetchFn,
        DOMParser: FakeDOMParser,
        htmx: { process() {} },
        scrollY: 0,
        scrollTo(_x, y) {
            windowObj.scrollY = y;
        },
        innerHeight: 800,
        matchMedia: () => ({ matches: false }),
        addEventListener: (name, fn) => addListener(winListeners, name, fn),
        removeEventListener: (name, fn) => winListeners.set(name, (winListeners.get(name) || []).filter((f) => f !== fn)),
        dispatchEvent(event) { windowEvents.push(event.type); },
        gymToast: (msg) => toasts.push(msg),
    };

    const context = {
        window: windowObj,
        document: documentObj,
        history: historyObj,
        location: locationObj,
        fetch: fetchFn,
        DOMParser: FakeDOMParser,
        htmx: windowObj.htmx,
        performance: { now: () => now },
        URL,
        URLSearchParams,
        AbortController,
        CustomEvent: class { constructor(type, opts = {}) { this.type = type; this.detail = opts.detail; } },
        HTMLFormElement: class {},
        FormData: class { constructor() {} },
        Event,
        setTimeout(fn, ms) {
            const timer = { fn, at: now + ms };
            timers.push(timer);
            return timer;
        },
        clearTimeout(timer) {
            if (timers.includes(timer)) timers.splice(timers.indexOf(timer), 1);
        },
        t: (str, ...args) => args.reduce((s, a, i) => s.replace(`{${i}}`, String(a)), str),
        console,
    };

    vm.createContext(context);
    vm.runInContext(NAV_SOURCE, context);

    return {
        window: windowObj,
        root,
        location: locationObj,
        requests,
        fullLoads,
        pushStates,
        toasts,
        pageEvents,
        transitions,
        get mainHtml() { return currentMain.html; },
        set dirty(v) { dirty = v; },
        set selecting(v) { selecting = v; },
        set sheetOpen(v) { sheetOpen = v; },
        set typed(v) { fields = v ? [{ value: "81.4", defaultValue: "" }] : []; },
        set focused(v) { fields = v ? [{ value: "", defaultValue: "" }] : []; activeElement = fields[0] || null; },
        set untouched(v) { fields = v ? [{ value: "80", defaultValue: "80" }] : []; },
        windowEvents,
        advanceTime(ms) { now += ms; },
        // Runs the timer that is due next, as if that much time had passed; false when none is waiting.
        fireTimer() {
            const next = timers.sort((a, b) => a.at - b.at).shift();
            if (!next) return false;
            now = Math.max(now, next.at);
            next.fn();
            return true;
        },
        fireDoc(name, event = {}) {
            for (const fn of docListeners.get(name) || []) fn(event);
        },
        fireWin(name, event = {}) {
            for (const fn of winListeners.get(name) || []) fn(event);
        },
    };
}

test("cached tab renders immediately while fresh fetch is pending, and skips re-swap when only tokens differ", async () => {
    const pending = deferred();
    let foodCalls = 0;
    const app = createApp({
        initialUrl: "/today",
        fetchHandler(url) {
            if (url.pathname === "/food") {
                foodCalls++;
                if (foodCalls === 1) {
                    return Promise.resolve(responseOf("/food", pageHtml({
                        tab: "food",
                        title: "Food",
                        token: "CfDJ8-first-token-AAA",
                        main: `<p>500 kcal</p><input name="__RequestVerificationToken" value="CfDJ8-form-1"><input name="requestId" value="11111111-2222-3333-4444-555555555555"><script nonce="n1"></script><span data-elapsed>01:02</span>`,
                    })));
                }
                return pending.promise;
            }
            if (url.pathname === "/train") {
                return Promise.resolve(responseOf("/train", pageHtml({ tab: "train", title: "Train", main: "<p>Upper A</p>" })));
            }
            throw new Error("unexpected " + url.href);
        },
    });

    await app.window.gymNav("/food");
    await app.window.gymNav("/train");
    assert.equal(app.mainHtml, "<p>Upper A</p>");

    const pagesBefore = app.pageEvents.length;
    const nav = app.window.gymNav("/food");
    await settle();

    assert.ok(app.mainHtml.includes("500 kcal"), "cached /food renders immediately before fresh fetch resolves");
    assert.equal(app.pageEvents.length, pagesBefore + 1);
    assert.equal(app.location.pathname, "/food");

    pending.resolve(responseOf("/food", pageHtml({
        tab: "food",
        title: "Food",
        token: "CfDJ8-second-token-BBB",
        main: `<p>500 kcal</p><input name="__RequestVerificationToken" value="CfDJ8-form-2"><input name="requestId" value="aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"><script nonce="n2"></script><span data-elapsed>01:45</span>`,
    })));
    await nav;

    assert.equal(app.pageEvents.length, pagesBefore + 1, "identical content apart from ephemeral tokens skips second swap");
});

test("when fresh tab HTML has real content changes, swaps in place keeping scroll and pushing history once", async () => {
    const pending = deferred();
    let foodCalls = 0;
    const app = createApp({
        initialUrl: "/today",
        fetchHandler(url) {
            if (url.pathname === "/food") {
                foodCalls++;
                if (foodCalls === 1) {
                    return Promise.resolve(responseOf("/food", pageHtml({ tab: "food", title: "Food", main: "<p>500 kcal</p>" })));
                }
                return pending.promise;
            }
            if (url.pathname === "/train") {
                return Promise.resolve(responseOf("/train", pageHtml({ tab: "train", title: "Train", main: "<p>Upper A</p>" })));
            }
            throw new Error("unexpected " + url.href);
        },
    });

    await app.window.gymNav("/food");
    await app.window.gymNav("/train");
    const pushesBefore = app.pushStates.length;
    const transitionsBefore = app.transitions.length;

    const nav = app.window.gymNav("/food");
    await settle();
    assert.equal(app.mainHtml, "<p>500 kcal</p>");
    assert.equal(app.pushStates.length, pushesBefore + 1);

    app.window.scrollY = 240;
    pending.resolve(responseOf("/food", pageHtml({ tab: "food", title: "Food", main: "<p>650 kcal</p>" })));
    await nav;

    assert.equal(app.mainHtml, "<p>650 kcal</p>", "fresh content updates in place");
    assert.equal(app.pushStates.length, pushesBefore + 1, "pushState is called only once across early and fresh swaps");
    assert.equal(app.transitions.length, transitionsBefore + 1, "fresh follow-up swap is instant without a second transition");
    assert.equal(app.window.scrollY, 240, "scroll position is preserved on fresh in-place update");
});

test("dirty edit, open sheet or field in use prevents fresh re-swap from clobbering user interaction", async () => {
    for (const mode of ["dirty", "sheetOpen", "selecting", "typed", "focused", "untouched"]) {
        const pending = deferred();
        let foodCalls = 0;
        const app = createApp({
            initialUrl: "/today",
            fetchHandler(url) {
                if (url.pathname === "/food") {
                    foodCalls++;
                    if (foodCalls === 1) {
                        return Promise.resolve(responseOf("/food", pageHtml({ tab: "food", title: "Food", main: "<p>old</p>" })));
                    }
                    return pending.promise;
                }
                return Promise.resolve(responseOf(url.pathname, pageHtml({ tab: url.pathname.slice(1), main: "<p>other</p>" })));
            },
        });

        await app.window.gymNav("/food");
        await app.window.gymNav("/train");
        const nav = app.window.gymNav("/food");
        await settle();
        assert.equal(app.mainHtml, "<p>old</p>");

        app[mode] = true;
        pending.resolve(responseOf("/food", pageHtml({ tab: "food", title: "Food", main: "<p>new</p>" })));
        await nav;

        // A field nobody touched is no reason to keep the old page.
        const expected = mode === "untouched" ? "<p>new</p>" : "<p>old</p>";
        assert.equal(app.mainHtml, expected, `after the fresh page arrives with the page ${mode}`);
    }
});

test("the request behind a kept tab is asked again after a lost connection, and its answer replaces the page", async () => {
    let foodCalls = 0;
    const app = createApp({
        initialUrl: "/today",
        fetchHandler(url) {
            if (url.pathname !== "/food") {
                return Promise.resolve(responseOf("/train", pageHtml({ tab: "train", main: "<p>train</p>" })));
            }
            foodCalls++;
            if (foodCalls === 2) return Promise.reject(new TypeError("offline"));
            const main = foodCalls === 1 ? "<p>old</p>" : "<p>new</p>";
            return Promise.resolve(responseOf("/food", pageHtml({ tab: "food", main })));
        },
    });
    await app.window.gymNav("/food");
    await app.window.gymNav("/train");
    const pushesBefore = app.pushStates.length;

    const nav = app.window.gymNav("/food");
    await settle();
    assert.equal(app.mainHtml, "<p>old</p>", "the kept page shows while there is no connection");
    assert.deepEqual(app.toasts, ["No connection. Trying again…"]);

    while (foodCalls < 3) assert.ok(app.fireTimer(), "a retry is scheduled");
    await nav;
    assert.equal(app.mainHtml, "<p>new</p>");
    assert.equal(app.pushStates.length, pushesBefore + 1, "one history entry for the visit");
    assert.deepEqual(app.windowEvents, ["gym:reached"], "the set queue hears that the server answers again");
    assert.deepEqual(app.fullLoads, []);
});

test("writes clear the tab cache so the next tab visit waits for fresh server HTML", async () => {
    const writes = [
        { name: "submit", trigger: (app) => app.fireDoc("submit", { defaultPrevented: true }) },
        { name: "non-GET htmx:beforeRequest", trigger: (app) => app.fireDoc("htmx:beforeRequest", { detail: { requestConfig: { verb: "post" } } }) },
        { name: "a queued set saved", trigger: (app) => app.window.gymForgetTabs() },
        { name: "change", trigger: (app) => app.fireDoc("change", {}) },
        { name: "POST gymNav", trigger: async (app) => { await app.window.gymNav("/train/start", { init: { method: "POST", body: "" } }); } },
    ];

    for (const write of writes) {
        const pending = deferred();
        let foodCalls = 0;
        const app = createApp({
            initialUrl: "/today",
            fetchHandler(url, init) {
                if (init?.method === "POST") {
                    return Promise.resolve(responseOf("/train", pageHtml({ tab: "train", main: "<p>after post</p>" })));
                }
                if (url.pathname === "/food") {
                    foodCalls++;
                    if (foodCalls === 1) {
                        return Promise.resolve(responseOf("/food", pageHtml({ tab: "food", main: "<p>stale food</p>" })));
                    }
                    return pending.promise;
                }
                return Promise.resolve(responseOf("/train", pageHtml({ tab: "train", main: "<p>train</p>" })));
            },
        });

        await app.window.gymNav("/food");
        await app.window.gymNav("/train");
        await write.trigger(app);

        const nav = app.window.gymNav("/food");
        await settle();
        assert.notEqual(app.mainHtml, "<p>stale food</p>", `${write.name} must clear cache before next /food visit`);

        pending.resolve(responseOf("/food", pageHtml({ tab: "food", main: "<p>fresh food</p>" })));
        await nav;
        assert.equal(app.mainHtml, "<p>fresh food</p>");
    }
});

test("a GET htmx:beforeRequest does not clear the tab cache", async () => {
    const pending = deferred();
    let foodCalls = 0;
    const app = createApp({
        initialUrl: "/today",
        fetchHandler(url) {
            if (url.pathname === "/food") {
                foodCalls++;
                if (foodCalls === 1) return Promise.resolve(responseOf("/food", pageHtml({ tab: "food", main: "<p>cached food</p>" })));
                return pending.promise;
            }
            return Promise.resolve(responseOf("/train", pageHtml({ tab: "train", main: "<p>train</p>" })));
        },
    });

    await app.window.gymNav("/food");
    await app.window.gymNav("/train");
    app.fireDoc("htmx:beforeRequest", { detail: { requestConfig: { verb: "get" } } });

    const nav = app.window.gymNav("/food");
    await settle();
    assert.equal(app.mainHtml, "<p>cached food</p>");
    pending.resolve(responseOf("/food", pageHtml({ tab: "food", main: "<p>cached food</p>" })));
    await nav;
});

test("responses with one-shot notices or Undo toasts are never cached", async () => {
    const oneShots = [
        `<div hidden data-undo-url="/undo/entry/1" data-undo-text="Deleted."></div><p>food</p>`,
        `<div hidden data-scroll-to="meal-dinner"></div><p>food</p>`,
        `<div class="banner is-success" role="status"><span>Saved.</span></div><p>food</p>`,
        `<div class="banner is-error" role="alert"><span>Failed.</span></div><p>food</p>`,
        `<div class="banner is-info" role="status"><span>Already saved.</span></div><p>food</p>`,
        `<header data-saved-review="11111111-2222-3333-4444-555555555555"></header><p>food</p>`,
    ];

    for (const main of oneShots) {
        const pending = deferred();
        let foodCalls = 0;
        const app = createApp({
            initialUrl: "/today",
            fetchHandler(url) {
                if (url.pathname === "/food") {
                    foodCalls++;
                    if (foodCalls === 1) return Promise.resolve(responseOf("/food", pageHtml({ tab: "food", main })));
                    return pending.promise;
                }
                return Promise.resolve(responseOf("/train", pageHtml({ tab: "train", main: "<p>train</p>" })));
            },
        });

        await app.window.gymNav("/food");
        await app.window.gymNav("/train");

        const nav = app.window.gymNav("/food");
        await settle();
        assert.equal(app.mainHtml, "<p>train</p>", `one-shot response must not be cached: ${main}`);

        pending.resolve(responseOf("/food", pageHtml({ tab: "food", main: "<p>clean food</p>" })));
        await nav;
        assert.equal(app.mainHtml, "<p>clean food</p>");
    }
});

test("signed-out state and user or shell mismatch never cache or serve another account's tab", async () => {
    // 1. Signed-out state does not cache
    {
        const pending = deferred();
        let foodCalls = 0;
        const app = createApp({
            initialUrl: "/today",
            userId: "",
            shell: "en-out",
            fetchHandler(url) {
                if (url.pathname === "/food") {
                    foodCalls++;
                    if (foodCalls === 1) {
                        return Promise.resolve(responseOf("/food", pageHtml({ userId: "", shell: "en-out", tab: "food", main: "<p>anon</p>" })));
                    }
                    return pending.promise;
                }
                return Promise.resolve(responseOf("/train", pageHtml({ userId: "", shell: "en-out", tab: "train", main: "<p>train</p>" })));
            },
        });

        await app.window.gymNav("/food");
        await app.window.gymNav("/train");
        const nav = app.window.gymNav("/food");
        await settle();
        assert.equal(app.mainHtml, "<p>train</p>", "signed-out responses must not be served from cache");
        pending.resolve(responseOf("/food", pageHtml({ userId: "", shell: "en-out", tab: "food", main: "<p>anon 2</p>" })));
        await nav;
    }

    // 2. User ID or shell mismatch clears and ignores cached entry
    for (const mutate of [(r) => { r.dataset.userId = "u2"; }, (r) => { r.dataset.shell = "bg-in"; }]) {
        const pending = deferred();
        let foodCalls = 0;
        const app = createApp({
            initialUrl: "/today",
            userId: "u1",
            shell: "en-in",
            fetchHandler(url) {
                if (url.pathname === "/food") {
                    foodCalls++;
                    if (foodCalls === 1) {
                        return Promise.resolve(responseOf("/food", pageHtml({ userId: "u1", shell: "en-in", tab: "food", main: "<p>user1 secret</p>" })));
                    }
                    return pending.promise;
                }
                return Promise.resolve(responseOf("/train", pageHtml({ userId: "u1", shell: "en-in", tab: "train", main: "<p>train</p>" })));
            },
        });

        await app.window.gymNav("/food");
        await app.window.gymNav("/train");
        mutate(app.root);

        const nav = app.window.gymNav("/food");
        await settle();
        assert.notEqual(app.mainHtml, "<p>user1 secret</p>", "mismatched user or shell must never see cached tab");

        pending.resolve(responseOf("/food", pageHtml({
            userId: app.root.dataset.userId,
            shell: app.root.dataset.shell,
            tab: "food",
            main: "<p>fresh account</p>",
        })));
        await nav;
        assert.equal(app.mainHtml, "<p>fresh account</p>");
    }
});

test("auth redirect or shell change on fresh response clears cache and triggers full load even with a sheet open", async () => {
    const pending = deferred();
    let foodCalls = 0;
    const app = createApp({
        initialUrl: "/today",
        fetchHandler(url) {
            if (url.pathname === "/food") {
                foodCalls++;
                if (foodCalls === 1) return Promise.resolve(responseOf("/food", pageHtml({ tab: "food", main: "<p>cached food</p>" })));
                return pending.promise;
            }
            return Promise.resolve(responseOf("/train", pageHtml({ tab: "train", main: "<p>train</p>" })));
        },
    });

    await app.window.gymNav("/food");
    await app.window.gymNav("/train");

    const nav = app.window.gymNav("/food");
    await settle();
    assert.equal(app.mainHtml, "<p>cached food</p>");
    app.sheetOpen = true;

    pending.resolve(responseOf("/account/login?returnUrl=%2Ffood", pageHtml({
        userId: "",
        shell: "en-out",
        tab: "account",
        main: "<p>Sign in</p>",
        hasTabbar: false,
    }), { redirected: true }));
    await nav;

    assert.deepEqual(app.fullLoads, ["https://plate.test/account/login?returnUrl=%2Ffood"]);
});

test("same-shell redirect on fresh response clears cache and replaces URL without double pushState", async () => {
    const pending = deferred();
    const pendingRetry = deferred();
    let trainCalls = 0;
    const app = createApp({
        initialUrl: "/today",
        fetchHandler(url) {
            if (url.pathname === "/train") {
                trainCalls++;
                if (trainCalls === 1) return Promise.resolve(responseOf("/train", pageHtml({ tab: "train", main: "<p>cached train</p>" })));
                if (trainCalls === 2) return pending.promise;
                return pendingRetry.promise;
            }
            return Promise.resolve(responseOf("/food", pageHtml({ tab: "food", main: "<p>food</p>" })));
        },
    });

    await app.window.gymNav("/train");
    await app.window.gymNav("/food");
    const pushesBefore = app.pushStates.length;

    const nav = app.window.gymNav("/train");
    await settle();
    assert.equal(app.mainHtml, "<p>cached train</p>");
    assert.equal(app.pushStates.length, pushesBefore + 1);

    pending.resolve(responseOf("/train/sessions/9", pageHtml({ tab: "train", depth: 2, main: "<p>active session</p>" }), { redirected: true }));
    await nav;

    assert.equal(app.mainHtml, "<p>active session</p>");
    assert.equal(app.location.pathname, "/train/sessions/9");
    assert.equal(app.pushStates.length, pushesBefore + 1, "redirect after early swap replaces history entry instead of pushing again");

    // The redirected /train entry was dropped from cache, so returning to /train does not flash the stale page.
    await app.window.gymNav("/food");
    const second = app.window.gymNav("/train");
    await settle();
    assert.equal(app.mainHtml, "<p>food</p>", "stale /train copy must not be shown early after a redirect cleared it");
    pendingRetry.resolve(responseOf("/train", pageHtml({ tab: "train", main: "<p>fresh train</p>" })));
    await second;
    assert.equal(app.mainHtml, "<p>fresh train</p>");
});

test("failed fresh fetch after early swap stays cleanly on page and shows toast", async () => {
    for (const failure of [
        () => Promise.reject(new TypeError("offline")),
        () => Promise.resolve(responseOf("/food", "server error", { status: 500 })),
    ]) {
        let foodCalls = 0;
        let fallbacks = 0;
        const app = createApp({
            initialUrl: "/today",
            fetchHandler(url) {
                if (url.pathname === "/food") {
                    foodCalls++;
                    if (foodCalls === 1) return Promise.resolve(responseOf("/food", pageHtml({ tab: "food", main: "<p>cached food</p>" })));
                    return failure();
                }
                return Promise.resolve(responseOf("/train", pageHtml({ tab: "train", main: "<p>train</p>" })));
            },
        });

        await app.window.gymNav("/food");
        await app.window.gymNav("/train");
        const pushesBefore = app.pushStates.length;

        let done = false;
        const nav = app.window.gymNav("/food", { fallback: () => { fallbacks++; } }).then(() => { done = true; });
        await settle();
        for (let i = 0; !done && i < 100; i++) {
            app.fireTimer();
            await settle();
        }
        await nav;

        assert.equal(app.mainHtml, "<p>cached food</p>");
        assert.equal(app.location.pathname, "/food");
        assert.equal(app.pushStates.length, pushesBefore + 1);
        assert.equal(fallbacks, 0, "must not run full-load fallback after showing cached tab");
        assert.deepEqual(app.fullLoads, []);
        assert.equal(app.toasts.at(-1), "Couldn't load the page.");
    }
});

test("cache only stores bare tab roots and expires after ten minutes", async () => {
    const pendingQuery = deferred();
    const pendingSettings = deferred();
    const pendingExpired = deferred();
    let queryCalls = 0, settingsCalls = 0, foodCalls = 0;

    const app = createApp({
        initialUrl: "/today",
        fetchHandler(url) {
            if (url.pathname === "/food" && url.search === "?date=2026-12-24") {
                queryCalls++;
                if (queryCalls === 1) return Promise.resolve(responseOf(url.href, pageHtml({ tab: "food", main: "<p>yesterday</p>" })));
                return pendingQuery.promise;
            }
            if (url.pathname === "/settings") {
                settingsCalls++;
                if (settingsCalls === 1) return Promise.resolve(responseOf("/settings", pageHtml({ tab: "settings", main: "<p>settings</p>" })));
                return pendingSettings.promise;
            }
            if (url.pathname === "/food" && !url.search) {
                foodCalls++;
                if (foodCalls === 1) return Promise.resolve(responseOf("/food", pageHtml({ tab: "food", main: "<p>today food</p>" })));
                return pendingExpired.promise;
            }
            return Promise.resolve(responseOf("/train", pageHtml({ tab: "train", main: "<p>train</p>" })));
        },
    });

    await app.window.gymNav("/food?date=2026-12-24");
    await app.window.gymNav("/settings");
    await app.window.gymNav("/food");
    await app.window.gymNav("/train");

    // Query string URL is not cached
    const navQuery = app.window.gymNav("/food?date=2026-12-24");
    await settle();
    assert.equal(app.mainHtml, "<p>train</p>");
    pendingQuery.resolve(responseOf("/food?date=2026-12-24", pageHtml({ tab: "food", main: "<p>yesterday fresh</p>" })));
    await navQuery;

    // /settings is not one of the four cached tabs
    const navSettings = app.window.gymNav("/settings");
    await settle();
    assert.equal(app.mainHtml, "<p>yesterday fresh</p>");
    pendingSettings.resolve(responseOf("/settings", pageHtml({ tab: "settings", main: "<p>settings fresh</p>" })));
    await navSettings;

    // TTL expiry after 10 minutes
    app.advanceTime(10 * 60000);
    const navExpired = app.window.gymNav("/food");
    await settle();
    assert.equal(app.mainHtml, "<p>settings fresh</p>", "expired cache entry must not be shown");
    pendingExpired.resolve(responseOf("/food", pageHtml({ tab: "food", main: "<p>today food fresh</p>" })));
    await navExpired;
    assert.equal(app.mainHtml, "<p>today food fresh</p>");
});

test("an in-flight GET from before a write cannot repopulate the cache after the write", async () => {
    const slowFood = deferred();
    const nextFood = deferred();
    let foodCalls = 0;

    const app = createApp({
        initialUrl: "/today",
        fetchHandler(url) {
            if (url.pathname === "/food") {
                foodCalls++;
                if (foodCalls === 1) return slowFood.promise;
                return nextFood.promise;
            }
            return Promise.resolve(responseOf("/train", pageHtml({ tab: "train", main: "<p>train</p>" })));
        },
    });

    const first = app.window.gymNav("/food");
    await settle();
    // Write happens while the GET is in flight.
    app.fireDoc("change", {});
    slowFood.resolve(responseOf("/food", pageHtml({ tab: "food", main: "<p>pre-write food</p>" })));
    await first;

    await app.window.gymNav("/train");
    const second = app.window.gymNav("/food");
    await settle();
    assert.equal(app.mainHtml, "<p>train</p>", "response fetched before a write must not be cached");

    nextFood.resolve(responseOf("/food", pageHtml({ tab: "food", main: "<p>post-write food</p>" })));
    await second;
    assert.equal(app.mainHtml, "<p>post-write food</p>");
});

test("empty data-saved-review still caches and plain() does not swallow real changes near data-elapsed", async () => {
    const pending = deferred();
    let foodCalls = 0;
    const app = createApp({
        initialUrl: "/today",
        fetchHandler(url) {
            if (url.pathname === "/food") {
                foodCalls++;
                if (foodCalls === 1) {
                    return Promise.resolve(responseOf("/food", pageHtml({
                        tab: "food",
                        main: `<header data-saved-review=""></header><span data-elapsed>01:02</span><p>500 kcal</p>`,
                    })));
                }
                return pending.promise;
            }
            return Promise.resolve(responseOf("/train", pageHtml({ tab: "train", main: "<p>train</p>" })));
        },
    });

    await app.window.gymNav("/food");
    await app.window.gymNav("/train");

    const nav = app.window.gymNav("/food");
    await settle();
    assert.ok(app.mainHtml.includes("500 kcal"), "normal /food with empty data-saved-review is cached");

    pending.resolve(responseOf("/food", pageHtml({
        tab: "food",
        main: `<header data-saved-review=""></header><span data-elapsed>01:15</span><p>501 kcal</p>`,
    })));
    await nav;
    assert.ok(app.mainHtml.includes("501 kcal"), "real change right after data-elapsed triggers in-place update");
});

test("re-tapping the active tab skips cache and a pointerdown prefetch is reused on a cached tab", async () => {
    const refreshPending = deferred();
    const prefetchedPending = deferred();
    let foodCalls = 0;
    const app = createApp({
        initialUrl: "/today",
        fetchHandler(url) {
            if (url.pathname === "/food") {
                foodCalls++;
                if (foodCalls === 1) return Promise.resolve(responseOf("/food", pageHtml({ tab: "food", main: "<p>food v1</p>" })));
                if (foodCalls === 2) return refreshPending.promise;
                return prefetchedPending.promise;
            }
            return Promise.resolve(responseOf("/train", pageHtml({ tab: "train", main: "<p>train</p>" })));
        },
    });

    await app.window.gymNav("/food");
    const pagesBeforeRefresh = app.pageEvents.length;
    const refresh = app.window.gymNav("/food");
    await settle();
    assert.equal(app.pageEvents.length, pagesBeforeRefresh, "re-tapping active tab waits for server instead of early swap");
    refreshPending.resolve(responseOf("/food", pageHtml({ tab: "food", main: "<p>food v2</p>" })));
    await refresh;
    assert.equal(app.mainHtml, "<p>food v2</p>");

    await app.window.gymNav("/train");
    // Simulate pointerdown prefetch on /food tab
    const foodLink = { href: `${ORIGIN}/food`, target: "", hasAttribute: () => false };
    app.fireDoc("pointerdown", { target: { closest: (s) => (s === "a[href]" ? foodLink : null) }, button: 0 });
    const reqsAfterPrefetch = app.requests.length;

    const nav = app.window.gymNav("/food");
    await settle();
    assert.equal(app.mainHtml, "<p>food v2</p>", "cached /food renders immediately");
    assert.equal(app.requests.length, reqsAfterPrefetch, "reuses the in-flight pointerdown prefetch without a duplicate request");

    prefetchedPending.resolve(responseOf("/food", pageHtml({ tab: "food", main: "<p>food v2</p>" })));
    await nav;
});

test("a report in the admin area is not asked for before the tap, since opening it marks it seen", async () => {
    const app = createApp({ fetchHandler: async (u) => responseOf(u.pathname, pageHtml({ tab: "today" })) });
    const touch = (path) => {
        const link = { href: ORIGIN + path, target: "", hasAttribute: () => false };
        app.fireDoc("pointerdown", { target: { closest: (s) => (s === "a[href]" ? link : null) }, button: 0 });
    };
    touch("/admin/feedback/7?status=New");
    assert.equal(app.requests.length, 0);
    touch("/admin/errors/7");
    assert.equal(app.requests.length, 1);
});
