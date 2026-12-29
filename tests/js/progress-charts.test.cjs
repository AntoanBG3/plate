const assert = require("node:assert/strict");
const { test } = require("node:test");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const rootDir = path.resolve(__dirname, "../..");
const progressSource = fs.readFileSync(path.join(rootDir, "src/Plate.Web/wwwroot/js/progress.js"), "utf8");
const navSource = fs.readFileSync(path.join(rootDir, "src/Plate.Web/wwwroot/js/nav.js"), "utf8");
const progressView = fs.readFileSync(path.join(rootDir, "src/Plate.Web/Views/Progress/Index.cshtml"), "utf8");

function makeTimers() {
    let nextId = 1;
    const frames = new Map();
    const timers = new Map();
    return {
        frames,
        timers,
        requestAnimationFrame(fn) {
            const id = nextId++;
            frames.set(id, fn);
            return id;
        },
        cancelAnimationFrame(id) {
            frames.delete(id);
        },
        setTimeout(fn) {
            const id = nextId++;
            timers.set(id, fn);
            return id;
        },
        clearTimeout(id) {
            timers.delete(id);
        },
        flushFrames() {
            const batch = Array.from(frames.entries());
            frames.clear();
            for (const [, fn] of batch) {
                fn(16);
            }
        },
        flushTimers() {
            const batch = Array.from(timers.entries());
            timers.clear();
            for (const [, fn] of batch) {
                fn();
            }
        },
        flushPaint() {
            this.flushFrames();
            this.flushTimers();
        },
    };
}

function makeProgressHarness({ withChart = true } = {}) {
    const timers = makeTimers();
    const created = [];
    const destroyed = [];
    const seenQueue = new Map();
    const visibleTargets = new Set();
    const storage = new Map();
    let theme = "dark";
    let themeObserverCallback = null;
    let themeObserverDisconnected = false;
    let schemeChangeHandler = null;
    const documentListeners = new Map();

    const tokens = {
        dark: {
            "--accent": "#0a84ff",
            "--label": "#ffffff",
            "--label-2": "#a1a1aa",
            "--label-3": "#71717a",
            "--separator": "#27272a",
            "--fill-strong": "#3f3f46",
            "--surface-2": "#18181b",
            "--volume-band": "rgba(48, 209, 88, 0.14)",
        },
        light: {
            "--accent": "#007aff",
            "--label": "#111111",
            "--label-2": "#52525b",
            "--label-3": "#71717a",
            "--separator": "#e4e4e7",
            "--fill-strong": "#d4d4d8",
            "--surface-2": "#ffffff",
            "--volume-band": "rgba(30, 160, 60, 0.14)",
        },
    };

    const section = (id) => ({ id: `${id}-section` });
    const canvas = (id) => {
        const block = section(id);
        return {
            id,
            isConnected: true,
            block,
            closest(selector) {
                return selector.includes(".columns") ? block : null;
            },
        };
    };

    const weightCanvas = canvas("weight-chart");
    const proteinCanvas = canvas("protein-chart");
    const elements = new Map([
        ["weight-chart", weightCanvas],
        ["weight-data", { textContent: JSON.stringify({ labels: ["1 Dec", "2 Dec", "3 Dec"], trend: [80, 80.1, 80.2], raw: [80, 80.2, 80.3] }) }],
        ["protein-chart", proteinCanvas],
        ["protein-data", { textContent: JSON.stringify({ labels: ["1 Dec"], eaten: [140], aim: [150], minimum: [120] }) }],
    ]);

    function ChartCtor(el, config) {
        this.canvas = el;
        this.config = config;
        this.destroyed = false;
        this.reset = () => {};
        this.update = () => {};
        this.destroy = () => {
            this.destroyed = true;
            destroyed.push(this);
        };
        created.push(this);
    }
    ChartCtor.defaults = { font: {}, plugins: { legend: {}, tooltip: {} }, elements: { line: {} } };

    let registeredInit = null;
    let cleanup = null;

    const rootEl = { dataset: { theme } };
    const bodyEl = {};

    const context = {
        console,
        JSON,
        Math,
        Number,
        Object,
        Array,
        String,
        Map,
        Set,
        Promise,
        t: (s, ...args) => args.reduce((acc, v, i) => acc.replace(`{${i}}`, String(v)), s),
        requestAnimationFrame: timers.requestAnimationFrame,
        cancelAnimationFrame: timers.cancelAnimationFrame,
        setTimeout: timers.setTimeout,
        clearTimeout: timers.clearTimeout,
        document: {
            documentElement: rootEl,
            body: bodyEl,
            getElementById: (id) => elements.get(id) || null,
            addEventListener: (name, fn) => documentListeners.set(name, fn),
            removeEventListener(name, fn) {
                if (documentListeners.get(name) === fn) {
                    documentListeners.delete(name);
                }
            },
        },
        sessionStorage: {
            getItem: (k) => (storage.has(k) ? storage.get(k) : null),
            setItem: (k, v) => storage.set(k, String(v)),
        },
        getComputedStyle(el) {
            if (el === bodyEl) {
                return { fontFamily: "Fira Sans" };
            }
            return {
                getPropertyValue: (name) => tokens[theme][name] || "",
            };
        },
        MutationObserver: class {
            constructor(cb) {
                themeObserverCallback = cb;
            }
            observe() {}
            disconnect() {
                themeObserverDisconnected = true;
            }
        },
        matchMedia(query) {
            if (query.includes("prefers-reduced-motion")) {
                return { matches: false };
            }
            return {
                matches: false,
                addEventListener(name, fn) {
                    if (name === "change") {
                        schemeChangeHandler = fn;
                    }
                },
                removeEventListener(name, fn) {
                    if (name === "change" && schemeChangeHandler === fn) {
                        schemeChangeHandler = null;
                    }
                },
            };
        },
        gymModule(name, init) {
            if (name === "progress") {
                registeredInit = init;
            }
        },
        gymWhenSeen(target, fn) {
            if (visibleTargets.has(target)) {
                fn(target);
                return;
            }
            if (!seenQueue.has(target)) {
                seenQueue.set(target, []);
            }
            seenQueue.get(target).push(fn);
        },
    };
    if (withChart) {
        context.Chart = ChartCtor;
    }
    context.window = context;

    vm.createContext(context);
    vm.runInContext(progressSource, context);

    return {
        timers,
        context,
        created,
        destroyed,
        weightCanvas,
        proteinCanvas,
        elements,
        canvas,
        dispatch: (name, target) => documentListeners.get(name)?.({ target }),
        seenQueue,
        visibleTargets,
        mount() {
            cleanup = registeredInit();
            return cleanup;
        },
        unmount() {
            if (cleanup) {
                cleanup();
                cleanup = null;
            }
        },
        reveal(target) {
            visibleTargets.add(target);
            const callbacks = seenQueue.get(target) || [];
            seenQueue.delete(target);
            callbacks.forEach((fn) => fn(target));
        },
        setTheme(next) {
            theme = next;
            rootEl.dataset.theme = next;
            if (themeObserverCallback) {
                themeObserverCallback();
            }
        },
        triggerSchemeChange() {
            if (schemeChangeHandler) {
                schemeChangeHandler();
            }
        },
        isObserverDisconnected: () => themeObserverDisconnected,
        hasSchemeListener: () => schemeChangeHandler !== null,
    };
}

test("progress charts wait until after paint and visibility before constructing", () => {
    const env = makeProgressHarness();
    env.visibleTargets.add(env.weightCanvas.block);

    env.mount();
    assert.equal(env.created.length, 0, "no charts are constructed synchronously during mount");

    env.timers.flushFrames();
    assert.equal(env.created.length, 0, "charts wait for the post-paint task after requestAnimationFrame");

    env.timers.flushTimers();
    assert.deepEqual(env.created.map((c) => c.canvas.id), ["weight-chart"], "only the visible chart mounts after paint");
    assert.ok(env.created[0].config.options.animation, "first sight animates the chart as it enters");
    assert.equal(env.seenQueue.get(env.proteinCanvas.block)?.length, 1, "off-screen chart waits on its section block");

    env.reveal(env.proteinCanvas.block);
    assert.deepEqual(env.created.map((c) => c.canvas.id), ["weight-chart", "protein-chart"]);
    assert.ok(env.created[1].config.options.animation, "scrolled-to chart animates on first sight");
});

test("redrawing for a theme change cancels stale pending callbacks and rebuilds visible charts cleanly", () => {
    const env = makeProgressHarness();
    env.visibleTargets.add(env.weightCanvas.block);

    env.mount();
    // Toggle theme before the initial paint callback even runs.
    env.setTheme("light");
    env.timers.flushPaint();

    assert.equal(env.created.length, 1, "cancelled first draw does not create a duplicate chart");
    assert.equal(env.created[0].config.data.datasets[0].borderColor, "#007aff", "visible chart uses light-theme accent");
    assert.equal(env.created[0].config.options.animation, false, "theme redraw skips entrance animation");

    // Capture the stale generation callback for protein-chart, then switch back to dark theme.
    const staleCallbacks = env.seenQueue.get(env.proteinCanvas.block).slice();
    assert.equal(staleCallbacks.length, 1);

    env.setTheme("dark");
    assert.equal(env.destroyed.length, 1, "redraw immediately destroys existing charts");
    env.timers.flushPaint();
    assert.equal(env.created.length, 2, "visible weight-chart is rebuilt after paint");
    assert.equal(env.created[1].config.data.datasets[0].borderColor, "#0a84ff");

    // Firing the stale callback from the light-theme generation must be a no-op.
    staleCallbacks.forEach((fn) => fn(env.proteinCanvas.block));
    assert.equal(env.created.length, 2, "stale gymWhenSeen callback cannot create an orphaned chart");

    // Revealing protein-chart now runs the latest generation only.
    env.reveal(env.proteinCanvas.block);
    assert.equal(env.created.length, 3);
    assert.equal(env.created[2].canvas.id, "protein-chart");
    assert.equal(env.created[2].config.data.datasets[1].borderColor, "#ffffff", "rebuilt chart uses dark-theme label token");

    // OS colour-scheme changes also destroy and redraw visible charts.
    env.triggerSchemeChange();
    assert.equal(env.destroyed.length, 3, "scheme change destroys all live charts");
    env.timers.flushPaint();
    assert.equal(env.created.length, 5, "visible charts rebuild after scheme change");
});

test("unmounting cancels pending timers and stale visibility callbacks so no orphaned charts are created", () => {
    const env = makeProgressHarness();
    env.visibleTargets.add(env.weightCanvas.block);

    env.mount();
    env.unmount();
    env.timers.flushPaint();
    assert.equal(env.created.length, 0, "unmounting before paint prevents any chart creation");
    assert.equal(env.isObserverDisconnected(), true);
    assert.equal(env.hasSchemeListener(), false);

    // Mount again, let weight-chart draw while protein-chart stays pending, then unmount and fire stale callbacks.
    env.mount();
    env.timers.flushPaint();
    assert.equal(env.created.length, 1);
    const pendingProtein = env.seenQueue.get(env.proteinCanvas.block).slice();
    assert.equal(pendingProtein.length, 1);

    env.unmount();
    assert.equal(env.destroyed.length, 1, "unmount destroys created charts");

    // Even if a stale observer callback fires after unmount (whether connected or disconnected), no chart is created.
    pendingProtein.forEach((fn) => fn(env.proteinCanvas.block));
    assert.equal(env.created.length, 1, "unmounted generation never constructs orphaned charts");
});

test("progress.js guards disconnected canvases and missing Chart global safely", () => {
    const withoutChart = makeProgressHarness({ withChart: false });
    assert.equal(withoutChart.mount(), undefined, "module exits cleanly when Chart is undefined");

    const env = makeProgressHarness();
    env.mount();
    env.timers.flushPaint();
    env.weightCanvas.isConnected = false;
    env.reveal(env.weightCanvas.block);
    assert.equal(env.created.length, 0, "disconnected canvas never constructs a chart even while Chart is defined");
});

test("a report swapped for another period gets new charts from the new data, until the page is left", () => {
    const env = makeProgressHarness();
    const series = (n) => ({ labels: Array(n).fill("1 Dec"), values: Array(n).fill(100) });
    const report = (n) => {
        const chart = env.canvas("balance-chart");
        env.visibleTargets.add(chart.block);
        env.elements.set("balance-chart", chart);
        env.elements.set("report-data", { textContent: JSON.stringify({
            weight: { labels: [], raw: [], average: [], line: [] }, balance: series(n), offTarget: series(n),
            macros: { labels: [], protein: [], carbs: [], fat: [] }, shares: null, training: series(1),
        }) });
        return chart;
    };
    ["weight-chart", "protein-chart"].forEach((id) => env.elements.delete(id));

    report(28);
    env.mount();
    env.timers.flushPaint();
    assert.deepEqual(env.created.map((c) => [c.canvas.id, c.config.data.labels.length]), [["balance-chart", 28]], "a chart without a canvas is left out");

    env.dispatch("htmx:afterSwap", { id: "something-else" });
    assert.equal(env.destroyed.length, 0, "only the report's own swap matters");

    const next = report(11);
    env.dispatch("htmx:afterSwap", { id: "report" });
    env.timers.flushPaint();
    assert.equal(env.destroyed.length, 1, "the chart of the old period is gone");
    assert.equal(env.created[1].canvas, next);
    assert.equal(env.created[1].config.data.labels.length, 11);

    env.unmount();
    env.dispatch("htmx:afterSwap", { id: "report" });
    env.timers.flushPaint();
    assert.equal(env.created.length, 2, "nothing is drawn once the page is left");
});

function makeNavHarness({ withViewTransition = false } = {}) {
    const timers = makeTimers();
    const listeners = new Map();
    const headScripts = [];
    const events = [];
    const responses = new Map();

    const makeAttrBag = (initial = {}) => {
        const map = new Map(Object.entries(initial));
        return {
            get attributes() {
                return Array.from(map.entries(), ([name, value]) => ({ name, value }));
            },
            hasAttribute: (name) => map.has(name),
            getAttribute: (name) => (map.has(name) ? map.get(name) : null),
            setAttribute: (name, value) => map.set(name, String(value)),
            removeAttribute: (name) => map.delete(name),
        };
    };

    const makeEl = (tag, attrs = {}) => Object.assign({
        tagName: tag,
        classList: {
            set: new Set(),
            add(c) { this.set.add(c); },
            remove(c) { this.set.delete(c); },
            toggle(c, on) { on ? this.set.add(c) : this.set.delete(c); },
        },
        dataset: Object.assign({}, attrs.dataset),
        focus() {},
        replaceWith(next) { this.replacedWith = next; },
        remove() { this.removed = true; },
        querySelector: () => null,
        querySelectorAll: () => [],
    }, makeAttrBag(attrs.attrs));

    const currentRoot = makeEl("HTML", { dataset: { shell: "en-in", userId: "u1", version: "v1", tab: "today", depth: "0" } });
    const currentBody = makeEl("BODY");
    let currentMain = makeEl("MAIN");
    const currentTopbar = makeEl("HEADER");
    const currentOverlays = makeEl("DIV");
    const currentShell = makeEl("DIV");
    currentShell.querySelector = (sel) => {
        if (sel === ".tabbar") return null;
        if (sel === ".topbar") return currentTopbar;
        if (sel === "#main") return currentMain;
        return null;
    };
    currentShell.replaceWith = (next) => {
        currentShell.swappedTo = next;
        currentMain = next.main;
    };

    const document = {
        documentElement: currentRoot,
        body: currentBody,
        title: "Today · Plate",
        scripts: [],
        head: {
            appendChild(el) {
                headScripts.push(el);
            },
        },
        createElement(tag) {
            return { tagName: tag.toUpperCase(), remove() { this.removed = true; } };
        },
        querySelector(sel) {
            if (sel === ".app-scale") return currentShell;
            return null;
        },
        querySelectorAll() {
            return [];
        },
        getElementById(id) {
            if (id === "overlays") return currentOverlays;
            if (id === "main") return currentMain;
            return null;
        },
        addEventListener(name, fn) {
            if (!listeners.has(name)) listeners.set(name, []);
            listeners.get(name).push(fn);
        },
        dispatchEvent(event) {
            events.push(event.type);
            (listeners.get(event.type) || []).forEach((fn) => fn(event));
        },
    };
    if (withViewTransition) {
        document.startViewTransition = (cb) => {
            cb();
            return {
                ready: Promise.resolve(),
                updateCallbackDone: Promise.resolve(),
                finished: Promise.resolve(),
                skipTransition() {},
            };
        };
    }

    const location = { href: "https://localhost/today", origin: "https://localhost", pathname: "/today", search: "", hash: "" };
    const history = {
        scrollRestoration: "auto",
        state: null,
        pushState(state, _title, url) {
            this.state = state;
            const u = new URL(url, location.href);
            location.href = u.href;
            location.pathname = u.pathname;
            location.search = u.search;
        },
        replaceState(state, _title, url) {
            this.state = state;
            if (url) {
                const u = new URL(url, location.href);
                location.href = u.href;
                location.pathname = u.pathname;
                location.search = u.search;
            }
        },
    };

    class FakeDOMParser {
        parseFromString(html) {
            const spec = JSON.parse(html);
            const nextRoot = makeEl("HTML", { dataset: { shell: "en-in", userId: "u1", version: "v1", tab: spec.tab || "progress", depth: "0" } });
            const nextBody = makeEl("BODY");
            const nextMain = makeEl("MAIN");
            const nextShell = makeEl("DIV");
            nextShell.main = nextMain;
            nextShell.querySelector = (sel) => (sel === "#main" ? nextMain : null);
            const nextOverlays = makeEl("DIV");
            const scriptNodes = (spec.scripts || []).map((s) => ({
                getAttribute: (name) => (name === "src" ? s.src : null),
                hasAttribute: (name) => name === "data-nav-defer" && !!s.defer,
                remove() { this.removed = true; },
            }));
            return {
                title: spec.title || "Progress · Plate",
                documentElement: nextRoot,
                body: nextBody,
                querySelector(sel) {
                    if (sel === ".app-scale") return nextShell;
                    return null;
                },
                querySelectorAll(sel) {
                    if (sel.includes("script[src]")) return scriptNodes;
                    return [];
                },
                getElementById(id) {
                    if (id === "overlays") return nextOverlays;
                    return null;
                },
            };
        }
    }

    const context = {
        console,
        URL,
        URLSearchParams,
        AbortController,
        Error,
        Promise,
        Map,
        Set,
        Array,
        Object,
        Number,
        String,
        CustomEvent: class {
            constructor(type, init) {
                this.type = type;
                this.detail = init?.detail;
            }
        },
        HTMLFormElement: class {},
        DOMParser: FakeDOMParser,
        document,
        location,
        history,
        htmx: { process() {} },
        performance: { now: () => 0 },
        scrollY: 0,
        innerHeight: 844,
        scrollTo() {},
        matchMedia: () => ({ matches: false }),
        addEventListener() {},
        removeEventListener() {},
        requestAnimationFrame: timers.requestAnimationFrame,
        cancelAnimationFrame: timers.cancelAnimationFrame,
        setTimeout: timers.setTimeout,
        clearTimeout: timers.clearTimeout,
        t: (s) => s,
        gymToast() {},
        fetch: async (url) => {
            const key = new URL(url, location.href).pathname;
            const spec = responses.get(key);
            assert.ok(spec, `unexpected fetch for ${key}`);
            return {
                url: new URL(key, location.href).href,
                status: 200,
                redirected: false,
                headers: { get: (h) => (h.toLowerCase() === "content-type" ? "text/html" : null) },
                text: async () => JSON.stringify(spec),
            };
        },
    };
    context.window = context;

    vm.createContext(context);
    vm.runInContext(navSource, context);

    return {
        timers,
        headScripts,
        events,
        responses,
        location,
        nav: (href, opts) => context.gymNav(href, opts),
    };
}

const flushMicrotasks = () => new Promise((r) => setImmediate(r));

test("nav.js swaps the page before loading data-nav-defer scripts and loads them in order after paint", async () => {
    const env = makeNavHarness({ withViewTransition: true });
    env.responses.set("/progress", {
        tab: "progress",
        title: "Progress · Plate",
        scripts: [
            { src: "/lib/chartjs/chart.umd.min.js?v=1", defer: true },
            { src: "/js/progress.js?v=1", defer: true },
        ],
    });

    let navDone = false;
    const navPromise = env.nav("/progress").then(() => { navDone = true; });
    await flushMicrotasks();
    assert.equal(navDone, true, "swap finishes immediately without waiting for deferred scripts");
    await navPromise;
    assert.equal(env.location.pathname, "/progress", "swap finishes immediately without waiting for deferred scripts");
    assert.deepEqual(env.events, ["gym:beforeswap", "gym:page"], "gym:page fires before deferred scripts load");
    assert.equal(env.headScripts.length, 0, "deferred scripts wait until after paint");

    env.timers.flushPaint();
    assert.deepEqual(env.headScripts.map((s) => s.src), ["/lib/chartjs/chart.umd.min.js?v=1"], "first deferred script starts after paint");

    env.headScripts[0].onload();
    await flushMicrotasks();
    assert.deepEqual(env.headScripts.map((s) => s.src), ["/lib/chartjs/chart.umd.min.js?v=1", "/js/progress.js?v=1"], "second deferred script loads only after the first finishes");
    env.headScripts[1].onload();
    await flushMicrotasks();
});

test("nav.js still loads non-deferred page scripts before swapping", async () => {
    const env = makeNavHarness();
    env.responses.set("/food/add", {
        tab: "food",
        scripts: [{ src: "/js/voice.js?v=1", defer: false }],
    });

    let finished = false;
    const navPromise = env.nav("/food/add").then(() => { finished = true; });
    await flushMicrotasks();
    assert.equal(finished, false, "swap waits for ordinary scripts");
    assert.equal(env.events.length, 0, "gym:page has not fired yet");
    assert.deepEqual(env.headScripts.map((s) => s.src), ["/js/voice.js?v=1"]);

    env.headScripts[0].onload();
    await navPromise;
    assert.equal(finished, true);
    assert.deepEqual(env.events, ["gym:beforeswap", "gym:page"]);
});

test("nav.js stops loading data-nav-defer scripts if navigation is superseded", async () => {
    const env = makeNavHarness();
    env.responses.set("/progress", {
        tab: "progress",
        scripts: [
            { src: "/lib/chartjs/chart.umd.min.js?v=1", defer: true },
            { src: "/js/progress.js?v=1", defer: true },
        ],
    });
    env.responses.set("/settings", { tab: "settings", scripts: [] });

    let firstNavDone = false;
    const firstNav = env.nav("/progress").then(() => { firstNavDone = true; });
    await flushMicrotasks();
    assert.equal(firstNavDone, true, "swap finishes before deferred scripts load");
    await firstNav;
    env.timers.flushPaint();
    assert.deepEqual(env.headScripts.map((s) => s.src), ["/lib/chartjs/chart.umd.min.js?v=1"]);

    // Navigate away while chart.umd.min.js is still loading.
    await env.nav("/settings");
    assert.equal(env.location.pathname, "/settings");

    // Chart.js finishes, but progress.js must NOT be loaded for the superseded navigation.
    env.headScripts[0].onload();
    await flushMicrotasks();
    assert.deepEqual(env.headScripts.map((s) => s.src), ["/lib/chartjs/chart.umd.min.js?v=1"]);

    // Navigating away before paint prevents even the first deferred script from starting.
    const env2 = makeNavHarness();
    env2.responses.set("/progress", {
        tab: "progress",
        scripts: [{ src: "/lib/chartjs/chart.umd.min.js?v=1", defer: true }],
    });
    env2.responses.set("/settings", { tab: "settings", scripts: [] });
    await env2.nav("/progress");
    await env2.nav("/settings");
    env2.timers.flushPaint();
    await flushMicrotasks();
    assert.equal(env2.headScripts.length, 0, "superseded navigation never loads deferred scripts after paint");
});

test("nav.js catches deferred script failures cleanly, skips dependents, and retries on revisit", async () => {
    const env = makeNavHarness();
    env.responses.set("/progress", {
        tab: "progress",
        scripts: [
            { src: "/lib/chartjs/chart.umd.min.js?v=1", defer: true },
            { src: "/js/progress.js?v=1", defer: true },
        ],
    });

    let unhandled = 0;
    const onUnhandled = () => { unhandled++; };
    process.on("unhandledRejection", onUnhandled);
    try {
        let navDone = false;
        const navPromise = env.nav("/progress").then(() => { navDone = true; });
        await flushMicrotasks();
        assert.equal(navDone, true, "swap finishes before deferred scripts load");
        await navPromise;
        env.timers.flushPaint();
        assert.equal(env.headScripts.length, 1);

        env.headScripts[0].onerror(new Error("offline"));
        await flushMicrotasks();
        assert.equal(unhandled, 0, "deferred script errors are caught without unhandled rejections");
        assert.equal(env.headScripts.length, 1, "dependent progress.js is not loaded after Chart.js fails");
        assert.equal(env.headScripts[0].removed, true, "failed script tag is removed");

        // Revisiting /progress retries loading Chart.js and then loads progress.js.
        await env.nav("/progress");
        env.timers.flushPaint();
        assert.equal(env.headScripts.length, 2, "failed deferred script is retried on revisit");
        env.headScripts[1].onload();
        await flushMicrotasks();
        assert.equal(env.headScripts.length, 3);
        assert.equal(env.headScripts[2].src, "/js/progress.js?v=1");
    } finally {
        process.off("unhandledRejection", onUnhandled);
    }
});

test("Progress view marks Chart.js and progress.js with data-nav-defer", () => {
    assert.match(progressView, /<script\b[^>]*chart\.umd\.min\.js[^>]*\bdata-nav-defer\b/);
    assert.match(progressView, /<script\b[^>]*progress\.js[^>]*\bdata-nav-defer\b/);
});
