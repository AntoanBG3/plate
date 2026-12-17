const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const test = require("node:test");
const vm = require("node:vm");

const source = fs.readFileSync(path.join(__dirname, "../../src/Plate.Web/wwwroot/js/voice.js"), "utf8");
const settle = () => new Promise(setImmediate);

// Runs voice.js against fake browser parts and mounts the module on a Type card. Returns what a test needs to drive it.
function load({ getUserMedia, fetchAnswer = { status: 200, body: JSON.stringify({ text: "200 g chicken breast" }) }, canRecord = true, decodeRate = 16000, recorderThrows = false, deferStop = false, decoding = null, decodedSeconds = 1 } = {}) {
    const listeners = {};
    const element = (extra = {}) => {
        const classes = new Set();
        const attributes = {};
        return {
            hidden: true,
            disabled: false,
            textContent: "",
            children: [],
            classList: { toggle(name, on) { if (on) classes.add(name); else classes.delete(name); }, contains: (name) => classes.has(name) },
            setAttribute(name, value) { attributes[name] = value; },
            getAttribute: (name) => attributes[name],
            append(child) { this.children.push(child); },
            addEventListener(name, callback) { listeners[name] = callback; },
            removeEventListener(name) { delete listeners[name]; },
            ...extra,
        };
    };
    const button = element();
    const status = element();
    // Every message the status line showed, so a test can see one that was replaced at once.
    const said = [];
    let statusText = "";
    Object.defineProperty(status, "textContent", { get: () => statusText, set(value) { statusText = value; if (value) said.push(value); } });
    const time = element();
    const inputs = [];
    const field = element({ value: "", maxLength: 1000, dispatchEvent(event) { inputs.push(event.type); } });
    const card = {
        querySelector: (selector) => ({ "[data-voice-toggle]": button, "[data-voice-status]": status, "[data-voice-time]": time, textarea: field })[selector],
    };

    const tracks = [];
    const recorders = [];
    class FakeRecorder {
        constructor() {
            if (recorderThrows) throw new Error("NotSupportedError");
            this.state = "inactive"; this.mimeType = "audio/webm;codecs=opus"; this.handlers = {}; recorders.push(this);
        }
        addEventListener(name, callback) { this.handlers[name] = callback; }
        start() { this.state = "recording"; }
        stop() {
            this.state = "inactive";
            if (!deferStop) this.flush();
        }
        // The browser's last "dataavailable", then "stop".
        flush() {
            this.handlers.dataavailable({ data: new Blob([new Uint8Array([1, 2, 3])]) });
            this.handlers.stop();
        }
    }
    const requests = [];
    const toasts = [];
    const windowEvents = {};
    let factory;
    let now = 0;
    const timers = new Map();
    const timeouts = [];
    const cleared = new Set();
    let lastTimer = 0;
    const context = {
        Blob, FormData, Float32Array, DataView, ArrayBuffer, Uint8Array, Event: class { constructor(type) { this.type = type; } },
        AbortController,
        console,
        document: { createElement: () => element() },
        navigator: {
            onLine: true,
            mediaDevices: canRecord ? {
                getUserMedia: getUserMedia || (async () => {
                    const track = { stopped: 0, stop() { this.stopped++; } };
                    tracks.push(track);
                    return { getTracks: () => [track] };
                }),
            } : undefined,
        },
        Date: { now: () => now },
        setInterval: (callback) => { timers.set(++lastTimer, callback); return lastTimer; },
        clearInterval: (id) => timers.delete(id),
        setTimeout: (callback) => { timeouts.push(callback); return timeouts.length; },
        clearTimeout: (id) => cleared.add(id),
        t: (text) => text,
        fetch: async (url, options) => {
            requests.push({ url, options });
            const headers = { "content-type": fetchAnswer.type || (fetchAnswer.status === 200 ? "application/json; charset=utf-8" : "") };
            return { ok: fetchAnswer.status === 200, status: fetchAnswer.status, headers: { get: (name) => headers[name.toLowerCase()] || null }, text: async () => fetchAnswer.body };
        },
    };
    context.window = {
        MediaRecorder: canRecord ? FakeRecorder : undefined,
        OfflineAudioContext: class {
            constructor(channels, length, rate) {
                if (rate !== decodeRate) throw new Error("rate");
                this.rate = rate;
            }
            async decodeAudioData() {
                if (decoding) await decoding;
                const samples = new Float32Array(Math.round(this.rate * decodedSeconds));
                samples.fill(0.5);
                return { numberOfChannels: 1, sampleRate: this.rate, getChannelData: () => samples };
            }
        },
        gymModule(_name, setup) { factory = setup; },
        gymToken: () => "token",
        gymToast: (text) => toasts.push(text),
        location: { pathname: "/food/add", search: "?date=2026-12-17&meal=Lunch", href: "" },
        addEventListener(name, callback) { windowEvents[name] = callback; },
        removeEventListener(name) { delete windowEvents[name]; },
    };
    context.MediaRecorder = context.window.MediaRecorder;
    context.OfflineAudioContext = context.window.OfflineAudioContext;
    vm.runInNewContext(source, context);
    const cleanup = factory(card);
    return {
        context, button, status, said, time, field, inputs, tracks, recorders, requests, toasts, windowEvents, timeouts, cleanup,
        // The intervals still running, and the minute's timeouts nothing cleared.
        intervals: () => timers.size,
        liveTimeouts: () => timeouts.filter((_, i) => !cleared.has(i + 1)),
        click: () => listeners.click(),
        advance(ms) { now += ms; },
        voice: context.window.gymVoice,
    };
}

test("encodes 16-bit mono PCM WAV with the samples clamped", async () => {
    const { voice } = load();
    const wav = await voice.encodeWav(new Float32Array([0, 1, -1, 2, -0.5]), 16000).arrayBuffer();
    const view = new DataView(wav);
    const text = (at) => String.fromCharCode(...new Uint8Array(wav, at, 4));

    assert.equal(wav.byteLength, 44 + 10);
    assert.deepEqual([text(0), text(8), text(12), text(36)], ["RIFF", "WAVE", "fmt ", "data"]);
    assert.equal(view.getUint32(4, true), 36 + 10);
    assert.deepEqual([view.getUint16(20, true), view.getUint16(22, true), view.getUint32(24, true), view.getUint16(34, true)], [1, 1, 16000, 16]);
    assert.equal(view.getUint32(40, true), 10);
    assert.deepEqual([0, 1, 2, 3, 4].map((i) => view.getInt16(44 + i * 2, true)), [0, 32767, -32768, 32767, -16384]);
});

test("mixes channels down and resamples linearly", () => {
    const { voice } = load();

    assert.deepEqual(Array.from(voice.mixdown([new Float32Array([1, 0]), new Float32Array([0, 0])])), [0.5, 0]);
    const down = voice.resample(new Float32Array([0, 1, 2, 3, 4, 5]), 48000, 16000);
    assert.deepEqual(Array.from(down), [0, 3]);
    const same = new Float32Array([1, 2]);
    assert.equal(voice.resample(same, 16000, 16000), same);
    assert.deepEqual(Array.from(voice.resample(new Float32Array([0, 1]), 8000, 16000)), [0, 0.5, 1, 1]);
});

test("puts what was heard on a line of its own, within the text box's length", () => {
    const { voice } = load();

    assert.equal(voice.appendText("", "a banana", 1000), "a banana");
    assert.equal(voice.appendText("rice  \n", "a banana", 1000), "rice\na banana");
    assert.equal(voice.appendText("rice", "a banana", 8), "rice\na b");
});

test("the microphone stays hidden where the browser can't record", () => {
    const { button } = load({ canRecord: false });
    assert.equal(button.hidden, true);
});

test("records, sends a WAV and puts the words in the text box", async () => {
    const phone = load();
    assert.equal(phone.button.hidden, false);
    phone.field.value = "150 g rice";

    phone.click();
    await settle();
    assert.equal(phone.button.classList.contains("is-recording"), true);
    assert.equal(phone.button.getAttribute("aria-pressed"), "true");
    assert.equal(phone.status.hidden, false);
    assert.equal(phone.time.textContent, "0:00");

    phone.advance(2400);
    phone.click();
    await settle();
    await settle();

    assert.equal(phone.requests.length, 1);
    const { url, options } = phone.requests[0];
    assert.equal(url, "/food/transcribe");
    assert.equal(options.headers.RequestVerificationToken, "token");
    const audio = options.body.get("audio");
    assert.equal(audio.type, "audio/wav");
    assert.equal(audio.size, 44 + 16000 * 2, "a second decoded at 16 kHz");
    assert.equal(phone.field.value, "150 g rice\n200 g chicken breast");
    assert.deepEqual(phone.inputs, ["input"]);
    assert.equal(phone.tracks[0].stopped, 1, "the microphone is released");
    assert.equal(phone.button.classList.contains("is-recording"), false);
    assert.equal(phone.button.disabled, false);
    assert.equal(phone.status.hidden, true);
});

test("a browser that can't decode at 16 kHz decodes at 48 kHz and the samples are resampled", async () => {
    const phone = load({ decodeRate: 48000 });

    phone.click();
    await settle();
    phone.advance(1000);
    phone.click();
    await settle();
    await settle();

    assert.equal(phone.requests[0].options.body.get("audio").size, 44 + 16000 * 2);
});

test("a tap without speech sends nothing", async () => {
    const phone = load();

    phone.click();
    await settle();
    phone.advance(300);
    phone.click();
    await settle();

    assert.equal(phone.requests.length, 0);
    assert.deepEqual(phone.toasts, ["Didn't catch that. Try again."]);
});

test("a refused microphone says how to allow it", async () => {
    const phone = load({ getUserMedia: async () => { throw Object.assign(new Error("no"), { name: "NotAllowedError" }); } });

    phone.click();
    await settle();

    assert.deepEqual(phone.toasts, ["Allow the microphone for this site to dictate."]);
    assert.equal(phone.button.classList.contains("is-recording"), false);
});

test("the server's message is shown and the text box is left alone", async () => {
    const phone = load({ fetchAnswer: { status: 400, type: "text/plain; charset=utf-8", body: "Record up to a minute at a time." } });
    phone.field.value = "rice";

    phone.click();
    await settle();
    phone.advance(1000);
    phone.click();
    await settle();
    await settle();

    assert.deepEqual(phone.toasts, ["Record up to a minute at a time."]);
    assert.equal(phone.field.value, "rice");
});

test("leaving the page drops the recording and releases the microphone", async () => {
    const phone = load();

    phone.click();
    await settle();
    phone.advance(5000);
    phone.cleanup();
    await settle();

    assert.equal(phone.requests.length, 0);
    assert.equal(phone.tracks[0].stopped, 1);
    assert.deepEqual(phone.toasts, []);
    assert.equal(phone.windowEvents.pagehide, undefined);
});

test("recording stops by itself after a minute", async () => {
    const phone = load();

    phone.click();
    await settle();
    phone.advance(60000);
    phone.timeouts.at(-1)();
    await settle();
    await settle();

    assert.equal(phone.recorders[0].state, "inactive");
    assert.equal(phone.requests.length, 1);
});

test("a microphone granted after the page was left is released, and a newer recording keeps going", async () => {
    const pending = [];
    const tracks = [];
    const phone = load({
        getUserMedia: () => new Promise((resolve) => pending.push(() => {
            const track = { stopped: 0, stop() { this.stopped++; } };
            tracks.push(track);
            resolve({ getTracks: () => [track] });
        })),
    });

    phone.click(); // the first request waits for the browser's prompt
    await settle();
    phone.windowEvents.pagehide(); // left, then came back from the back-forward cache
    phone.click();
    await settle();
    pending[1]();
    await settle();
    pending[0]();
    await settle();

    assert.equal(tracks[1].stopped, 1, "the late stream of the left page is released");
    assert.equal(tracks[0].stopped, 0, "the newer recording's microphone stays on");
    assert.equal(phone.button.classList.contains("is-recording"), true);
    phone.advance(1000);
    phone.click();
    await settle();
    await settle();
    assert.equal(tracks[0].stopped, 1);
    assert.equal(phone.requests.length, 1);
});

test("a recorder that can't start releases the microphone and says so", async () => {
    const phone = load({ recorderThrows: true });

    phone.click();
    await settle();

    assert.equal(phone.tracks[0].stopped, 1);
    assert.deepEqual(phone.toasts, ["Couldn't start the microphone."]);
    assert.equal(phone.button.disabled, false);
});

test("a recording that ends with an error releases the microphone and sends nothing", async () => {
    const phone = load();

    phone.click();
    await settle();
    phone.recorders[0].handlers.error();
    await settle();

    assert.equal(phone.tracks[0].stopped, 1);
    assert.deepEqual(phone.toasts, ["The recording stopped. Try again."]);
    assert.equal(phone.requests.length, 0);
    assert.equal(phone.button.classList.contains("is-recording"), false);
});

test("a recording that ran past the minute sends its first minute and says so", async () => {
    const phone = load({ decodedSeconds: 64 });

    phone.click();
    await settle();
    phone.advance(64000); // the phone slept through the timer
    phone.click();
    await settle();
    await settle();

    assert.equal(phone.requests.length, 1);
    assert.equal(phone.requests[0].options.body.get("audio").size, 44 + 60 * 16000 * 2, "what the server takes");
    assert.equal(phone.field.value, "200 g chicken breast");
    assert.deepEqual(phone.toasts, ["Only the first minute was turned into text."]);
});

test("words that don't fit in the text box are left out, and it says so", async () => {
    const phone = load();
    phone.field.maxLength = 20;
    phone.field.value = "150 g rice";

    phone.click();
    await settle();
    phone.advance(1000);
    phone.click();
    await settle();
    await settle();

    assert.equal(phone.field.value, "150 g rice\n200 g chi");
    assert.deepEqual(phone.toasts, ["Not all of what you said fit in the text box."]);
});

test("words that fit in the text box are added without a message", async () => {
    const phone = load();
    phone.field.value = "150 g rice";

    phone.click();
    await settle();
    phone.advance(1000);
    phone.click();
    await settle();
    await settle();

    assert.deepEqual(phone.toasts, []);
});

test("a 413 says to keep to a minute", async () => {
    const phone = load({ fetchAnswer: { status: 413, body: "" } });

    phone.click();
    await settle();
    phone.advance(1000);
    phone.click();
    await settle();
    await settle();

    assert.deepEqual(phone.toasts, ["Record up to a minute at a time."]);
});

test("leaving the page while the recording is decoded sends nothing", async () => {
    let decoded;
    const phone = load({ decoding: new Promise((resolve) => { decoded = resolve; }) });

    phone.click();
    await settle();
    phone.advance(1000);
    phone.click();
    await settle();
    phone.cleanup();
    decoded();
    await settle();
    await settle();

    assert.equal(phone.requests.length, 0);
    assert.deepEqual(phone.toasts, []);
});

test("the microphone stays on until the recorder has handed over its last data", async () => {
    const phone = load({ deferStop: true });

    phone.click();
    await settle();
    phone.advance(1000);
    phone.click();
    assert.equal(phone.tracks[0].stopped, 0, "stopping the track first can cut the end off on Safari");
    assert.equal(phone.button.classList.contains("is-working"), true);

    phone.recorders[0].flush();
    await settle();
    await settle();
    assert.equal(phone.tracks[0].stopped, 1);
    assert.equal(phone.requests.length, 1);
});

test("a recording the browser ends itself stops the clock and the minute's timer", async () => {
    const phone = load();

    phone.click();
    await settle();
    phone.advance(2000);
    phone.recorders[0].state = "inactive"; // a call took the microphone: "stop" without a tap or an "error"
    phone.recorders[0].flush();
    await settle();
    await settle();

    assert.equal(phone.requests.length, 1, "what was recorded is sent");
    assert.equal(phone.intervals(), 0, "the clock stops");
    assert.equal(phone.time.textContent, "");
    assert.equal(phone.liveTimeouts().length, 0, "the minute's timer can't stop a later recording");
    phone.click();
    await settle();
    assert.equal(phone.button.classList.contains("is-recording"), true);
    assert.equal(phone.liveTimeouts().length, 1);
});

test("a 400 that is a whole error page isn't shown as the message", async () => {
    const phone = load({ fetchAnswer: { status: 400, type: "text/html; charset=utf-8", body: "<!DOCTYPE html><html><body>Bad request</body></html>" } });

    phone.click();
    await settle();
    phone.advance(1000);
    phone.click();
    await settle();
    await settle();

    assert.deepEqual(phone.toasts, ["Couldn't turn that into text. Try again or type it."]);
});

test("a session that ran out goes to sign in and comes back to the page", async () => {
    const phone = load({ fetchAnswer: { status: 401, body: "" } });
    phone.field.value = "rice";

    phone.click();
    await settle();
    phone.advance(1000);
    phone.click();
    await settle();
    await settle();

    assert.equal(phone.context.window.location.href, "/account/login?returnUrl=%2Ffood%2Fadd%3Fdate%3D2026-12-17%26meal%3DLunch");
    assert.deepEqual(phone.toasts, []);
    assert.equal(phone.field.value, "rice");
});

test("a late \"stop\" from a recording left behind doesn't touch the next one", async () => {
    const phone = load({ deferStop: true });

    phone.click();
    await settle();
    phone.advance(1000);
    phone.windowEvents.pagehide(); // left while recording; its "stop" is still to come
    phone.click(); // a new recording, after coming back
    await settle();
    phone.recorders[0].flush();
    await settle();
    await settle();

    assert.equal(phone.intervals(), 1, "the new recording's clock runs on");
    assert.equal(phone.liveTimeouts().length, 1, "so does its minute's timer");
    assert.equal(phone.requests.length, 0, "nothing of the left recording is sent");
    assert.equal(phone.button.classList.contains("is-recording"), true);
});

test("a recorder error followed by its \"stop\" sends nothing, and the next recording works", async () => {
    const phone = load();

    phone.click();
    await settle();
    phone.advance(2000);
    phone.recorders[0].state = "inactive";
    phone.recorders[0].handlers.error();
    phone.recorders[0].flush();
    await settle();
    await settle();

    assert.equal(phone.requests.length, 0);
    assert.deepEqual(phone.toasts, ["The recording stopped. Try again."]);
    phone.click();
    await settle();
    phone.advance(1000);
    phone.click();
    await settle();
    await settle();
    assert.equal(phone.requests.length, 1);
});

test("a stop a little past the minute is sent whole, without a message", async () => {
    const phone = load({ decodedSeconds: 60.5 });

    phone.click();
    await settle();
    phone.advance(60500);
    phone.click();
    await settle();
    await settle();

    assert.equal(phone.requests[0].options.body.get("audio").size, 44 + 60.5 * 16000 * 2);
    assert.deepEqual(phone.toasts, []);
});

test("a full text box that already ends with the same words still says they didn't fit", async () => {
    const phone = load();
    phone.field.maxLength = 30;
    phone.field.value = "rice, and 200 g chicken breast"; // full: 30 characters, ending with what is heard

    phone.click();
    await settle();
    phone.advance(1000);
    phone.click();
    await settle();
    await settle();

    assert.equal(phone.field.value, "rice, and 200 g chicken breast");
    assert.deepEqual(phone.toasts, ["Not all of what you said fit in the text box."]);
});

test("leaving the page while recording doesn't announce that the words are being read", async () => {
    const phone = load();

    phone.click();
    await settle();
    phone.advance(2000);
    phone.windowEvents.pagehide();
    await settle();

    assert.equal(phone.said.includes("Turning speech into text…"), false);
    assert.equal(phone.tracks[0].stopped, 1);
    assert.equal(phone.button.disabled, false);
});
