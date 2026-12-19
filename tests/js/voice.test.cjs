const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const test = require("node:test");
const vm = require("node:vm");

const source = fs.readFileSync(path.join(__dirname, "../../src/Plate.Web/wwwroot/js/voice.js"), "utf8");
const settle = () => new Promise(setImmediate);

// Runs voice.js against fake browser parts and mounts the module on a Type card. Returns what a test needs to drive it.
function load({ getUserMedia, fetchAnswer = { status: 200, body: JSON.stringify({ text: "200 g chicken breast" }) }, canRecord = true, decodeRate = 16000, recorderThrows = false, deferStop = false, decoding = null, decodedSeconds = 1, answering = null, audio = false, reducedMotion = false, stopThrows = false } = {}) {
    const element = (extra = {}) => {
        const classes = new Set();
        const attributes = {};
        const listeners = {};
        return {
            hidden: true,
            disabled: false,
            textContent: "",
            children: [],
            listeners,
            focused: 0,
            classList: { toggle(name, on) { if (on) classes.add(name); else classes.delete(name); }, contains: (name) => classes.has(name) },
            setAttribute(name, value) { attributes[name] = value; },
            getAttribute: (name) => attributes[name],
            append(child) { this.children.push(child); },
            addEventListener(name, callback) { listeners[name] = callback; },
            removeEventListener(name) { delete listeners[name]; },
            focus() { this.focused++; focus.push(this); },
            ...extra,
        };
    };
    // Every element that was given focus, in order.
    const focus = [];
    const button = element();
    const bar = element();
    const cancel = element();
    const stop = element();
    const send = element();
    const status = element();
    // Every message the status line showed, so a test can see one that was replaced at once.
    const said = [];
    let statusText = "";
    Object.defineProperty(status, "textContent", { get: () => statusText, set(value) { statusText = value; if (value) said.push(value); } });
    const time = element();
    const inputs = [];
    const field = element({ hidden: false, value: "", maxLength: 1000, dispatchEvent(event) { inputs.push(event.type); } });
    // The form "Read it" sends: what each requestSubmit was given, and whether the text box was back on screen then.
    const submits = [];
    const submitButton = element();
    const form = { querySelector: (selector) => (selector === "button[type=submit]" ? submitButton : null), requestSubmit(submitter) { submits.push({ submitter, fieldShown: !field.hidden }); } };
    // With audio: Web Audio, a canvas and animation frames. The analyser hears `level` in every sample; the canvas keeps
    // each capsule drawn (its height) since it was last cleared.
    const meter = { level: 0, contexts: [], frames: [], drawn: [], arcs: [] };
    const canvas = audio ? {
        clientWidth: 130, clientHeight: 20, width: 0, height: 0,
        getContext: () => ({
            setTransform() {}, fill() {}, closePath() {},
            clearRect() { meter.drawn = []; },
            beginPath() { meter.arcs = []; },
            arc(x, y) {
                meter.arcs.push(y);
                if (meter.arcs.length === 2) meter.drawn.push(meter.arcs[1] - meter.arcs[0] + 3);
            },
        }),
    } : undefined;
    const card = element({
        querySelector: (selector) => ({ "[data-voice-toggle]": button, "[data-voice-bar]": bar, "[data-voice-cancel]": cancel, "[data-voice-stop]": stop, "[data-voice-send]": send, "[data-voice-status]": status, "[data-voice-time]": time, "[data-voice-wave]": canvas, textarea: field })[selector],
        closest: (selector) => (selector === "form" ? form : null),
    });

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
            if (stopThrows) throw Object.assign(new Error("stop"), { name: "InvalidStateError" });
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
    const reports = [];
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
        document: { createElement: () => element(), get activeElement() { return focus.at(-1); } },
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
        performance: { now: () => now },
        requestAnimationFrame: (callback) => meter.frames.push(callback),
        cancelAnimationFrame: () => { meter.frames = []; },
        getComputedStyle: () => ({ color: "rgb(244, 244, 245)" }),
        setInterval: (callback) => { timers.set(++lastTimer, callback); return lastTimer; },
        clearInterval: (id) => timers.delete(id),
        setTimeout: (callback) => { timeouts.push(callback); return timeouts.length; },
        clearTimeout: (id) => cleared.add(id),
        t: (text) => text,
        fetch: async (url, options) => {
            requests.push({ url, options });
            if (answering) {
                await Promise.race([answering, new Promise((_, reject) => options.signal.addEventListener("abort", () => reject(Object.assign(new Error("aborted"), { name: "AbortError" }))))]);
            }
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
        AudioContext: audio ? class {
            constructor() {
                if (audio === "broken") throw new Error("NotSupportedError");
                this.closed = 0;
                meter.contexts.push(this);
            }
            createMediaStreamSource() { return { connect: (node) => { this.analyser = node; } }; }
            createAnalyser() { return { fftSize: 0, getFloatTimeDomainData: (samples) => samples.fill(meter.level) }; }
            async resume() { this.resumed = (this.resumed || 0) + 1; }
            async close() { this.closed++; }
        } : undefined,
        requestAnimationFrame: audio ? () => {} : undefined,
        matchMedia: (query) => ({ matches: reducedMotion && query.includes("reduce") }),
        devicePixelRatio: 3,
        gymModule(_name, setup) { factory = setup; },
        gymToken: () => "token",
        gymToast: (text) => toasts.push(text),
        gymReport: (category, error) => reports.push([category, error.name]),
        location: { pathname: "/food/add", search: "?date=2026-12-17&meal=Lunch", href: "" },
        addEventListener(name, callback) { windowEvents[name] = callback; },
        removeEventListener(name) { delete windowEvents[name]; },
    };
    context.MediaRecorder = context.window.MediaRecorder;
    context.OfflineAudioContext = context.window.OfflineAudioContext;
    vm.runInNewContext(source, context);
    const cleanup = factory(card);
    return {
        context, button, bar, card, status, said, time, field, inputs, tracks, recorders, requests, toasts, reports, windowEvents, timeouts, cleanup,
        submits, submitButton, focus, stopButton: stop, sendButton: send, cancelButton: cancel,
        // The intervals still running, and the minute's timeouts nothing cleared.
        intervals: () => timers.size,
        liveTimeouts: () => timeouts.filter((_, i) => !cleared.has(i + 1)),
        click: () => button.listeners.click(),
        stop: () => stop.listeners.click(),
        send: () => send.listeners.click(),
        cancel: () => cancel.listeners.click(),
        // The bar is open and the microphone is on, or the bar is open and the words are on their way.
        recording: () => !bar.hidden && !bar.classList.contains("is-working"),
        working: () => !bar.hidden && bar.classList.contains("is-working"),
        advance(ms) { now += ms; },
        meter,
        // Runs the animation frame that is waiting, at the current time.
        frame() { const waiting = meter.frames; meter.frames = []; waiting.forEach((callback) => callback(now)); },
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
    assert.equal(phone.recording(), true);
    assert.equal(phone.field.hidden, true, "the bar takes the text box's place");
    assert.equal(phone.button.hidden, true);
    assert.equal(phone.focus.at(-1), phone.stopButton);
    assert.equal(phone.status.hidden, false);
    assert.equal(phone.time.textContent, "0:00");

    phone.advance(2400);
    phone.stop();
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
    assert.equal(phone.recording(), false);
    assert.equal(phone.bar.hidden, true);
    assert.equal(phone.field.hidden, false);
    assert.equal(phone.button.hidden, false);
    assert.equal(phone.button.disabled, false);
    assert.equal(phone.status.hidden, true);
    assert.equal(phone.focus.at(-1), phone.field, "back to the text box to check the words");
    assert.deepEqual(phone.submits, [], "stop only puts the words in the box");
});

test("a browser that can't decode at 16 kHz decodes at 48 kHz and the samples are resampled", async () => {
    const phone = load({ decodeRate: 48000 });

    phone.click();
    await settle();
    phone.advance(1000);
    phone.stop();
    await settle();
    await settle();

    assert.equal(phone.requests[0].options.body.get("audio").size, 44 + 16000 * 2);
});

test("a tap without speech sends nothing", async () => {
    const phone = load();

    phone.click();
    await settle();
    phone.advance(300);
    phone.stop();
    await settle();

    assert.equal(phone.requests.length, 0);
    assert.deepEqual(phone.toasts, ["Didn't catch that. Try again."]);
});

test("a refused microphone says how to allow it", async () => {
    const phone = load({ getUserMedia: async () => { throw Object.assign(new Error("no"), { name: "NotAllowedError" }); } });

    phone.click();
    await settle();

    assert.deepEqual(phone.toasts, ["Allow the microphone for this site to dictate."]);
    assert.equal(phone.recording(), false);
});

test("the server's message is shown and the text box is left alone", async () => {
    const phone = load({ fetchAnswer: { status: 400, type: "text/plain; charset=utf-8", body: "Record up to a minute at a time." } });
    phone.field.value = "rice";

    phone.click();
    await settle();
    phone.advance(1000);
    phone.stop();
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
    assert.equal(phone.recording(), true);
    phone.advance(1000);
    phone.stop();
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
    assert.equal(phone.recording(), false);
});

test("a recording that ran past the minute sends its first minute and says so", async () => {
    const phone = load({ decodedSeconds: 64 });

    phone.click();
    await settle();
    phone.advance(64000); // the phone slept through the timer
    phone.stop();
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
    phone.stop();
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
    phone.stop();
    await settle();
    await settle();

    assert.deepEqual(phone.toasts, []);
});

test("a 413 says to keep to a minute", async () => {
    const phone = load({ fetchAnswer: { status: 413, body: "" } });

    phone.click();
    await settle();
    phone.advance(1000);
    phone.stop();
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
    phone.stop();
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
    phone.stop();
    assert.equal(phone.tracks[0].stopped, 0, "stopping the track first can cut the end off on Safari");
    assert.equal(phone.working(), true);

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
    assert.equal(phone.recording(), true);
    assert.equal(phone.liveTimeouts().length, 1);
});

test("a 400 that is a whole error page isn't shown as the message", async () => {
    const phone = load({ fetchAnswer: { status: 400, type: "text/html; charset=utf-8", body: "<!DOCTYPE html><html><body>Bad request</body></html>" } });

    phone.click();
    await settle();
    phone.advance(1000);
    phone.stop();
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
    phone.stop();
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
    assert.equal(phone.recording(), true);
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
    phone.stop();
    await settle();
    await settle();
    assert.equal(phone.requests.length, 1);
});

test("a stop a little past the minute is sent whole, without a message", async () => {
    const phone = load({ decodedSeconds: 60.5 });

    phone.click();
    await settle();
    phone.advance(60500);
    phone.stop();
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
    phone.stop();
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

test("a quiet level is a dot and a loud one a capsule up to 12 px", () => {
    const { voice } = load();

    assert.equal(voice.barHeight(0), 3);
    assert.equal(voice.barHeight(Number.NaN), 3);
    assert.equal(voice.barHeight(0.001), 3, "-60 dB, below the quiet line");
    assert.equal(voice.barHeight(10 ** (-50 / 20)), 3);
    assert.equal(voice.barHeight(10 ** (-32 / 20)), 5.25, "halfway in decibels is a quarter of the height above a dot");
    assert.equal(voice.barHeight(0.2), 12, "-14 dB and over");
    assert.equal(voice.barHeight(1), 12);
    const levels = [0.005, 0.01, 0.02, 0.05, 0.1, 0.2].map(voice.barHeight);
    assert.deepEqual(levels, [...levels].sort((a, b) => a - b), "louder is never shorter");
});

test("as many bars fit as the width takes, 3 px dots 3 px apart", () => {
    const { voice } = load();

    assert.deepEqual([0, 2, 3, 8, 9, 130].map(voice.barCount), [0, 0, 1, 1, 2, 22]);
});

test("the level is the samples' root mean square", () => {
    const { voice } = load();

    assert.equal(voice.rms(new Float32Array([0.5, -0.5, 0.5, -0.5])), 0.5);
    assert.equal(voice.rms(new Float32Array(0)), 0);
});

test("while recording, the status line is only the privacy note", async () => {
    const phone = load();

    phone.click();
    await settle();

    assert.equal(phone.status.hidden, false);
    assert.equal(phone.status.textContent, "");
    assert.deepEqual(phone.status.children.map((c) => c.textContent), ["Your voice goes to an AI model through OpenRouter and isn't kept."]);
});

test("cancel drops the recording, releases the microphone and brings the typed text back", async () => {
    const phone = load();
    phone.field.value = "150 g rice";

    phone.click();
    await settle();
    phone.advance(3000);
    phone.cancel();
    await settle();
    await settle();

    assert.equal(phone.requests.length, 0, "nothing is sent");
    assert.equal(phone.tracks[0].stopped, 1);
    assert.equal(phone.bar.hidden, true);
    assert.equal(phone.field.hidden, false);
    assert.equal(phone.field.value, "150 g rice");
    assert.equal(phone.focus.at(-1), phone.field);
    assert.deepEqual(phone.toasts, []);
    assert.equal(phone.intervals(), 0);
    assert.equal(phone.liveTimeouts().length, 0);
});

test("cancel while the words are on their way aborts the request and adds nothing", async () => {
    const phone = load({ answering: new Promise(() => {}) });
    phone.field.value = "150 g rice";

    phone.click();
    await settle();
    phone.advance(2000);
    phone.send();
    await settle();
    await settle();
    assert.equal(phone.requests.length, 1);
    assert.equal(phone.working(), true);
    assert.equal(phone.cancelButton.disabled, false, "cancel still works while waiting");

    phone.cancel();
    await settle();
    await settle();

    assert.equal(phone.requests[0].options.signal.aborted, true);
    assert.equal(phone.field.value, "150 g rice");
    assert.equal(phone.field.hidden, false);
    assert.deepEqual(phone.submits, []);
    assert.deepEqual(phone.toasts, []);
    assert.deepEqual(phone.inputs, []);
});

test("while the words are on their way, stop and send are disabled and the one tapped spins", async () => {
    let answer;
    const phone = load({ answering: new Promise((resolve) => { answer = resolve; }) });

    phone.click();
    await settle();
    phone.advance(2000);
    phone.send();
    await settle();

    assert.equal(phone.stopButton.disabled, true);
    assert.equal(phone.sendButton.disabled, true);
    assert.equal(phone.sendButton.classList.contains("is-busy"), true);
    assert.equal(phone.stopButton.classList.contains("is-busy"), false);
    assert.equal(phone.status.textContent, "Turning speech into text…");
    answer();
    await settle();
    await settle();
    assert.equal(phone.sendButton.classList.contains("is-busy"), false);
});

test("send puts the words in the box and then sends the form as Read it does", async () => {
    const phone = load();
    phone.field.value = "150 g rice";

    phone.click();
    await settle();
    phone.advance(2000);
    phone.send();
    await settle();
    await settle();

    assert.equal(phone.field.value, "150 g rice\n200 g chicken breast");
    assert.deepEqual(phone.inputs, ["input"]);
    assert.equal(phone.submits.length, 1);
    assert.equal(phone.submits[0].submitter, phone.submitButton, "through the Read it button");
    assert.equal(phone.submits[0].fieldShown, true, "the text box is back before the form is checked");
    assert.equal(phone.focus.includes(phone.field), false, "no keyboard for a form on its way");
    assert.equal(phone.tracks[0].stopped, 1);
});

test("send doesn't read anything when the words couldn't be turned into text", async () => {
    const phone = load({ fetchAnswer: { status: 400, type: "text/plain; charset=utf-8", body: "Didn't catch that. Try again." } });
    phone.field.value = "rice";

    phone.click();
    await settle();
    phone.advance(1000);
    phone.send();
    await settle();
    await settle();

    assert.deepEqual(phone.submits, []);
    assert.deepEqual(phone.toasts, ["Didn't catch that. Try again."]);
    assert.equal(phone.field.value, "rice");
    assert.equal(phone.focus.at(-1), phone.field);
});

test("send leaves words that didn't all fit in the box for the user to check", async () => {
    const phone = load();
    phone.field.maxLength = 20;
    phone.field.value = "150 g rice";

    phone.click();
    await settle();
    phone.advance(1000);
    phone.send();
    await settle();
    await settle();

    assert.equal(phone.field.value, "150 g rice\n200 g chi");
    assert.deepEqual(phone.submits, []);
    assert.deepEqual(phone.toasts, ["Not all of what you said fit in the text box."]);
});

test("the level is read from the recording's stream and drawn newest on the right", async () => {
    const phone = load({ audio: true });

    phone.click();
    assert.equal(phone.meter.contexts.length, 1, "the AudioContext is made in the tap, before the microphone is granted");
    await settle();
    const [audio] = phone.meter.contexts;
    assert.ok(audio.analyser, "the stream feeds an analyser");

    phone.meter.level = 0.001;
    phone.advance(90);
    phone.frame();
    phone.meter.level = 0.5;
    phone.advance(90);
    phone.frame();
    assert.deepEqual(phone.meter.drawn, [3, 12], "a dot, then the loud one to its right");

    phone.advance(400);
    phone.stop();
    await settle();
    await settle();
    assert.equal(audio.closed, 1, "closed once the recording stops");
    assert.equal(phone.meter.frames.length, 0, "the bars stop moving");
});

test("cancel closes the AudioContext with the microphone", async () => {
    const phone = load({ audio: true });

    phone.click();
    await settle();
    phone.cancel();

    assert.equal(phone.meter.contexts[0].closed, 1);
    assert.equal(phone.tracks[0].stopped, 1);
});

test("with reduced motion the level is a still row of dots and no audio is read", async () => {
    const phone = load({ audio: true, reducedMotion: true });

    phone.click();
    await settle();

    assert.equal(phone.meter.contexts.length, 0);
    assert.equal(phone.meter.drawn.length, 22, "the canvas's width of dots");
    assert.ok(phone.meter.drawn.every((height) => height === 3));
    assert.equal(phone.recording(), true);
});

test("where an AudioContext can't be made the level is a still row of dots and the recording goes on", async () => {
    const phone = load({ audio: "broken" });

    phone.click();
    await settle();
    assert.equal(phone.recording(), true);
    assert.ok(phone.meter.drawn.length > 0 && phone.meter.drawn.every((height) => height === 3));

    phone.advance(1000);
    phone.stop();
    await settle();
    await settle();
    assert.equal(phone.requests.length, 1);
});

test("a loud moment at the end of one recording doesn't stand up at the start of the next", async () => {
    const phone = load({ audio: true });

    phone.click();
    await settle();
    phone.meter.level = 0.5;
    phone.advance(30);
    phone.frame(); // heard, but not yet a bar
    phone.cancel();

    phone.click();
    await settle();
    phone.meter.level = 0.001;
    phone.advance(90);
    phone.frame();
    assert.deepEqual(phone.meter.drawn, [3]);
});

test("Read it waits while the bar is open and is back before send uses it", async () => {
    let answer;
    const phone = load({ answering: new Promise((resolve) => { answer = resolve; }) });

    phone.click();
    await settle();
    assert.equal(phone.submitButton.disabled, true, "recording");
    phone.advance(2000);
    const submits = phone.submits;
    phone.send();
    await settle();
    assert.equal(phone.submitButton.disabled, true, "working");
    answer();
    await settle();
    await settle();

    assert.equal(submits.length, 1);
    assert.equal(phone.submitButton.disabled, false);
});

test("Read it comes back after cancel", async () => {
    const phone = load();

    phone.click();
    await settle();
    phone.cancel();

    assert.equal(phone.submitButton.disabled, false);
});

test("stop tapped from the keyboard leaves focus on cancel while the words are on their way", async () => {
    const phone = load({ answering: new Promise(() => {}) });

    phone.click();
    await settle();
    assert.equal(phone.focus.at(-1), phone.stopButton);
    phone.advance(2000);
    phone.stop();
    await settle();

    assert.equal(phone.working(), true);
    assert.equal(phone.focus.at(-1), phone.cancelButton);
});

test("a recorder that throws on stop still closes the bar and releases the microphone", async () => {
    const cancelled = load({ stopThrows: true });
    cancelled.click();
    await settle();
    cancelled.cancel();
    assert.equal(cancelled.bar.hidden, true);
    assert.equal(cancelled.tracks[0].stopped, 1);
    assert.equal(cancelled.intervals(), 0);

    const stopped = load({ stopThrows: true });
    stopped.click();
    await settle();
    stopped.advance(2000);
    stopped.stop();
    await settle();
    assert.equal(stopped.bar.hidden, true);
    assert.equal(stopped.tracks[0].stopped, 1);
    assert.equal(stopped.requests.length, 0);
    assert.deepEqual(stopped.toasts, ["The recording stopped. Try again."]);
});

test("the AudioContext is resumed in the tap, before the microphone is granted", async () => {
    const phone = load({ audio: true, getUserMedia: () => new Promise(() => {}) });

    phone.click();

    assert.equal(phone.meter.contexts.length, 1);
    assert.equal(phone.meter.contexts[0].resumed, 1, "Safari starts a context only inside the gesture");
});

test("a microphone or recorder that fails is reported, a refused microphone is not", async () => {
    const failing = (name) => ({ getUserMedia: async () => { throw Object.assign(new Error("x"), { name }); } });
    for (const [options, expected] of [
        [failing("NotReadableError"), [["microphone", "NotReadableError"]]],
        [failing("NotAllowedError"), []],
        [{ recorderThrows: true }, [["recorder-start", "Error"]]],
    ]) {
        const phone = load(options);
        phone.click();
        await settle();
        assert.deepEqual(phone.reports, expected);
    }

    const phone = load({ stopThrows: true });
    phone.click();
    await settle();
    phone.stop();
    await settle();
    assert.deepEqual(phone.reports, [["recorder-stop", "InvalidStateError"]]);
});
