const assert = require("node:assert/strict");
const { test } = require("node:test");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const source = (name) => fs.readFileSync(path.join(__dirname, "../../src/Plate.Web/wwwroot/js", name), "utf8");
const settle = () => new Promise(setImmediate);
const named = (name, message = "secret detail") => Object.assign(new Error(message), { name });

// queue.js and feedback.js in a fake page, and every request they send.
function page({ owner = "A", storage = {}, fetch } = {}) {
    const windowEvents = {};
    const requests = [];
    const store = { getItem: () => null, setItem() {}, removeItem() {} };
    const context = {
        URLSearchParams, Date, console, AbortController,
        document: {
            readyState: "complete", documentElement: { dataset: { userId: owner, version: "1.2.3" } },
            addEventListener() {}, body: { addEventListener() {} }, getElementById: () => null, querySelector: () => null,
        },
        navigator: { onLine: true }, location: { pathname: "/food/add", search: "?q=secret", origin: "https://plate.test" },
        localStorage: { ...store, ...storage }, sessionStorage: store,
        setInterval() {}, setTimeout() {}, clearTimeout() {}, t: (s) => s,
        fetch: (url, options) => {
            requests.push({ url, fields: Object.fromEntries(options.body) });
            return fetch ? fetch(requests.length) : Promise.resolve({ ok: true, status: 204 });
        },
    };
    context.window = {
        addEventListener: (name, fn) => (windowEvents[name] ??= []).push(fn),
        gymModule() {}, gymToken: () => "token", location: context.location,
    };
    vm.createContext(context);
    vm.runInContext(source("queue.js"), context);
    vm.runInContext(source("feedback.js"), context);
    return { context, requests, window: context.window, fire: (name, event) => (windowEvents[name] || []).forEach((fn) => fn(event)) };
}

test("a handled failure is sent as its category and the error's name only", () => {
    const app = page();
    app.window.gymReport("camera", named("NotReadableError"));

    assert.deepEqual(app.requests, [{ url: "/feedback/client-error", fields: { message: "NotReadableError: camera" } }]);
});

test("a name that isn't an error's name is left out", () => {
    const app = page();
    app.window.gymReport("camera", { name: "oats, 80 g" });
    app.window.gymReport("microphone", undefined);

    assert.deepEqual(app.requests.map((r) => r.fields.message), ["Error: camera", "Error: microphone"]);
});

test("the same failure is sent once, another category or name again", () => {
    const app = page();
    for (let i = 0; i < 3; i++) app.window.gymReport("queue-save", named("QuotaExceededError"));
    app.window.gymReport("queue-load", named("QuotaExceededError"));
    app.window.gymReport("queue-save", named("SecurityError"));

    assert.deepEqual(app.requests.map((r) => r.fields.message),
        ["QuotaExceededError: queue-save", "QuotaExceededError: queue-load", "SecurityError: queue-save"]);
});

test("nothing is sent while signed out", () => {
    const app = page({ owner: "" });
    app.window.gymReport("camera", named("NotReadableError"));

    assert.equal(app.requests.length, 0);
});

test("an uncaught error still carries its page and version", () => {
    const app = page();
    app.fire("error", { message: "Uncaught TypeError: x", error: { stack: "at y" }, filename: "" });

    assert.deepEqual(app.requests[0].fields, { message: "Uncaught TypeError: x", stack: "at y", page: "/food/add?q=secret", version: "1.2.3" });
});

test("browser storage that can't be read or written is reported", () => {
    const refuse = (name) => () => { throw named(name); };
    const app = page({ storage: { getItem: refuse("SecurityError"), setItem: refuse("QuotaExceededError") } });
    const queue = app.window.gymQueue("gym.pendingSets");
    queue.load();
    queue.save([{ weightKg: 60 }]);

    assert.deepEqual(app.requests.map((r) => r.fields), [{ message: "SecurityError: queue-load" }, { message: "QuotaExceededError: queue-save" }]);
});

test("a lost error report is noted once, sent when the signal is back, and never in a loop", async () => {
    const app = page({ fetch: () => Promise.reject(named("TypeError")) });
    app.window.gymReport("camera", named("NotReadableError"));
    await settle();
    assert.equal(app.requests.length, 1, "nothing is sent again right after a failure");

    for (let i = 0; i < 3; i++) {
        app.fire("online");
        await settle();
    }
    assert.deepEqual(app.requests.map((r) => r.fields.message), ["NotReadableError: camera", "TypeError: error-report"]);
});

test("a service worker that can't be registered is reported", async () => {
    const reports = [];
    const quiet = { addEventListener() {}, querySelectorAll: () => [], querySelector: () => null, getElementById: () => null };
    const context = {
        console, URL, URLSearchParams, setTimeout() {}, clearTimeout() {}, t: (s) => s, location: { pathname: "/" },
        document: { ...quiet, body: { ...quiet, getAttribute: () => null }, documentElement: { ...quiet, dataset: {} } },
        navigator: { serviceWorker: { register: () => Promise.reject(named("SecurityError")) } },
        window: { addEventListener() {}, gymModule() {}, gymReport: (category, error) => reports.push([category, error.name]) },
    };
    vm.runInNewContext(source("site.js"), context);
    await settle();

    assert.deepEqual(reports, [["service-worker", "SecurityError"]]);
});
