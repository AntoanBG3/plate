const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const test = require("node:test");
const vm = require("node:vm");

const source = fs.readFileSync(path.join(__dirname, "../../src/Plate.Web/wwwroot/js/photo.js"), "utf8");
const settle = () => new Promise(setImmediate);

// Mounts photo.js on a fake photo button. pick() is what choosing a file does.
function load({ answer = { status: 200, body: JSON.stringify({ url: "/food/review/1?run=2" }) }, fetching = null, note = "", shrinkFails = false, inSheet = false } = {}) {
    const element = (extra = {}) => {
        const classes = new Set();
        const listeners = {};
        return {
            listeners,
            classList: { toggle(name, on) { if (on) classes.add(name); else classes.delete(name); }, contains: (name) => classes.has(name) },
            addEventListener(name, callback) { listeners[name] = callback; },
            removeEventListener(name) { delete listeners[name]; },
            removeAttribute() {},
            ...extra,
        };
    };
    const sheet = element();
    const input = element({ value: "", files: [], disabled: false });
    const button = element();
    const root = element({
        hidden: true, dataset: { date: "2026-10-05", meal: "Lunch" },
        querySelector: (selector) => (selector === "[data-photo]" ? input : button),
        closest: (selector) => (selector === ".sheet" && inSheet ? sheet : null),
    });
    const sent = [];
    const toasts = [];
    const location = { pathname: "/food/add", search: "?tab=text", href: "" };
    const navigator = { onLine: true };
    const window = element({
        location,
        gymModule: (_, init) => init(root),
        gymImage: { shrink: async () => { if (shrinkFails) throw new Error("decode"); return { blob: "small", width: 10, height: 10 }; } },
        gymToast: (text) => toasts.push(text),
        gymToken: () => "token",
    });
    class FormData { constructor() { this.map = {}; } append(k, v) { this.map[k] = v; } set(k, v) { this.map[k] = v; } }
    const fetch = async (url, options) => {
        sent.push({ url, fields: options.body.map });
        if (fetching) await fetching;
        return { ok: answer.status === 200, status: answer.status, headers: { get: () => answer.type || "text/plain" }, text: async () => answer.body };
    };
    vm.runInNewContext(source, { window, document: { getElementById: () => ({ value: note }) }, navigator, FormData, AbortController, fetch, t: (s) => s, encodeURIComponent, JSON });
    return {
        root, input, button, sheet, sent, toasts, location, navigator, window,
        pick() { input.files = ["file"]; input.listeners.change(); },
    };
}

test("a photo is sent with the text box as its note and opens the review", async () => {
    const page = load({ note: " half of it " });
    assert.equal(page.root.hidden, false, "shown once the script runs");
    page.pick();
    await settle();
    await settle();
    assert.deepEqual(page.sent, [{ url: "/food/photo", fields: { photo: "small", date: "2026-10-05", meal: "Lunch", note: "half of it" } }]);
    assert.equal(page.location.href, "/food/review/1?run=2");
    assert.equal(page.input.disabled, true, "busy until the next page is there");
});

test("a second pick while a photo is read sends nothing", async () => {
    let finish;
    const page = load({ fetching: new Promise((resolve) => { finish = resolve; }) });
    page.pick();
    await settle();
    assert.ok(page.root.classList.contains("is-busy"));
    page.pick();
    await settle();
    finish();
    await settle();
    assert.equal(page.sent.length, 1);
});

test("closing the add sheet gives the photo up", async () => {
    let finish;
    const page = load({ inSheet: true, fetching: new Promise((resolve) => { finish = resolve; }) });
    page.pick();
    await settle();
    page.sheet.listeners["sheet:close"]();
    assert.equal(page.input.disabled, false);
    finish();
    await settle();
    await settle();
    assert.equal(page.location.href, "", "the review doesn't open any more");
    assert.deepEqual(page.toasts, []);
});

test("an error is shown and the button works again", async () => {
    for (const [answer, message] of [
        [{ status: 400, body: "Couldn't find food in that photo." }, "Couldn't find food in that photo."],
        [{ status: 400, body: "<html>", type: "text/html" }, "Couldn't read the photo. Try again or describe the meal in words."],
        [{ status: 429, body: "" }, "Too many photos for now. Try again in a few minutes."],
    ]) {
        const page = load({ answer });
        page.pick();
        await settle();
        await settle();
        assert.deepEqual(page.toasts, [message]);
        assert.equal(page.location.href, "");
        assert.equal(page.input.disabled, false);
    }
});

test("a picture the phone can't open is never sent", async () => {
    const page = load({ shrinkFails: true });
    page.pick();
    await settle();
    assert.equal(page.sent.length, 0);
    assert.deepEqual(page.toasts, ["Couldn't read that picture. Try another photo."]);
});

test("an expired session signs in again and comes back", async () => {
    const page = load({ answer: { status: 401, body: "" } });
    page.pick();
    await settle();
    await settle();
    assert.equal(page.location.href, "/account/login?returnUrl=%2Ffood%2Fadd%3Ftab%3Dtext");
});

test("offline the button is disabled", () => {
    const page = load();
    page.navigator.onLine = false;
    page.window.listeners.offline();
    assert.equal(page.input.disabled, true);
    assert.ok(page.button.classList.contains("is-disabled"));
});
