// Voice input on the Type tab (SPEC 6.7). The microphone records with MediaRecorder until it is tapped again or a minute
// has passed. The recording is then decoded and written here as 16 kHz mono 16-bit WAV: every speech-to-text model takes
// WAV, but not all take the WebM or MP4 browsers record. /food/transcribe answers with the words heard, which go into
// the text box on a line of their own for the user to check before "Read it". Nothing is sent before the user stops.
(function () {
    "use strict";

    const RATE = 16000;
    const MAX_SECONDS = 60;
    const MIN_SECONDS = 0.5;

    // The average of the channels, sample by sample.
    function mixdown(channels) {
        if (channels.length === 1) {
            return channels[0];
        }
        const mixed = new Float32Array(channels[0].length);
        for (const channel of channels) {
            for (let i = 0; i < mixed.length; i++) {
                mixed[i] += channel[i] / channels.length;
            }
        }
        return mixed;
    }

    // Linear interpolation from one sample rate to another; speech needs nothing finer.
    function resample(samples, from, to) {
        if (from === to) {
            return samples;
        }
        const out = new Float32Array(Math.floor(samples.length * to / from));
        for (let i = 0; i < out.length; i++) {
            const at = i * from / to;
            const left = Math.floor(at);
            const right = Math.min(left + 1, samples.length - 1);
            out[i] = samples[left] + (samples[right] - samples[left]) * (at - left);
        }
        return out;
    }

    // A RIFF WAVE file: a 44-byte header, then the samples as 16-bit little-endian integers.
    function encodeWav(samples, rate) {
        const view = new DataView(new ArrayBuffer(44 + samples.length * 2));
        const text = (at, s) => [...s].forEach((c, i) => view.setUint8(at + i, c.charCodeAt(0)));
        text(0, "RIFF");
        view.setUint32(4, 36 + samples.length * 2, true);
        text(8, "WAVE");
        text(12, "fmt ");
        view.setUint32(16, 16, true);
        view.setUint16(20, 1, true); // PCM
        view.setUint16(22, 1, true); // mono
        view.setUint32(24, rate, true);
        view.setUint32(28, rate * 2, true);
        view.setUint16(32, 2, true);
        view.setUint16(34, 16, true);
        text(36, "data");
        view.setUint32(40, samples.length * 2, true);
        for (let i = 0; i < samples.length; i++) {
            const s = Math.max(-1, Math.min(1, samples[i]));
            view.setInt16(44 + i * 2, s < 0 ? s * 0x8000 : s * 0x7fff, true);
        }
        return new Blob([view.buffer], { type: "audio/wav" });
    }

    // What was typed, then what was heard on a line of its own, cut to the text box's length.
    function appendText(current, heard, max) {
        const before = current.replace(/\s+$/, "");
        return (before ? `${before}\n${heard}` : heard).slice(0, max);
    }

    // Decoding through an OfflineAudioContext at 16 kHz resamples as it decodes; a browser that refuses that rate
    // decodes at 48 kHz and the samples are resampled here. A recording more than a second past the minute (a phone that
    // slept through the timer) keeps its first minute; up to a second over is a late stop, which the server takes whole.
    async function toWav(blob) {
        const data = await blob.arrayBuffer();
        let decoded;
        try {
            decoded = await new OfflineAudioContext(1, 1, RATE).decodeAudioData(data.slice(0));
        } catch {
            decoded = await new OfflineAudioContext(1, 1, 48000).decodeAudioData(data);
        }
        const channels = Array.from({ length: decoded.numberOfChannels }, (_, i) => decoded.getChannelData(i));
        const samples = resample(mixdown(channels), decoded.sampleRate, RATE);
        const cut = samples.length > (MAX_SECONDS + 1) * RATE;
        return { wav: encodeWav(cut ? samples.subarray(0, MAX_SECONDS * RATE) : samples, RATE), cut };
    }

    window.gymVoice = { mixdown, resample, encodeWav, appendText };

    window.gymModule("voice", (card) => {
        const button = card.querySelector("[data-voice-toggle]");
        const status = card.querySelector("[data-voice-status]");
        const time = card.querySelector("[data-voice-time]");
        const field = card.querySelector("textarea");
        // Safari has had all three since 14.5; older ones only have a prefixed, callback-style OfflineAudioContext.
        const canRecord = !!(navigator.mediaDevices && navigator.mediaDevices.getUserMedia && window.MediaRecorder && window.OfflineAudioContext);
        if (!button || !canRecord) {
            return undefined; // the microphone stays hidden
        }
        button.hidden = false;

        // idle, starting (asking for the microphone), recording or working (sending and waiting).
        let state = "idle";
        // Each recording's number: one that was cancelled finds a newer number and drops what it was doing.
        let session = 0;
        let stream = null;
        let recorder = null;
        let ticker = null;
        let limit = null;
        let request = null;

        function show(next, message, note) {
            state = next;
            button.classList.toggle("is-recording", next === "recording");
            button.classList.toggle("is-working", next === "working");
            button.setAttribute("aria-pressed", String(next === "recording"));
            button.setAttribute("aria-label", next === "recording" ? t("Stop dictation") : t("Dictate"));
            button.disabled = next === "starting" || next === "working" || (next === "idle" && !navigator.onLine);
            time.textContent = "";
            status.hidden = !message;
            status.textContent = message || "";
            if (note) {
                const small = document.createElement("small");
                small.textContent = note;
                status.append(small);
            }
        }

        function fail(message) {
            show("idle");
            window.gymToast?.(message);
        }

        function stopTracks(own) {
            own.getTracks().forEach((track) => track.stop());
            if (stream === own) {
                stream = null;
            }
        }

        function release() {
            clearInterval(ticker);
            clearTimeout(limit);
            if (stream) {
                stopTracks(stream);
            }
        }

        function tick(startedAt) {
            const seconds = Math.floor((Date.now() - startedAt) / 1000);
            time.textContent = `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, "0")}`;
        }

        async function start() {
            const mine = ++session;
            show("starting");
            let own;
            try {
                own = await navigator.mediaDevices.getUserMedia({ audio: { channelCount: 1, echoCancellation: true, noiseSuppression: true, autoGainControl: true } });
            } catch (error) {
                if (mine === session) {
                    fail(error && error.name === "NotAllowedError" ? t("Allow the microphone for this site to dictate.") : t("Couldn't start the microphone."));
                }
                return;
            }
            if (mine !== session) {
                stopTracks(own); // the page was left while the browser asked; a newer recording keeps its own stream
                return;
            }
            stream = own;
            const chunks = [];
            const startedAt = Date.now();
            try {
                const rec = new MediaRecorder(own);
                rec.addEventListener("dataavailable", (event) => event.data.size && chunks.push(event.data));
                // "stop" comes after the last "dataavailable". The microphone is released only then: Safari can cut off
                // the end of a recording whose track stopped first.
                rec.addEventListener("stop", () => {
                    stopTracks(own);
                    // The browser can end a recording itself, with "stop" and no "error" (a call takes the microphone, a
                    // headset is unplugged). No tap stopped the clock then, and the minute's timer would cut the next
                    // recording short.
                    if (mine === session) {
                        clearInterval(ticker);
                        clearTimeout(limit);
                        recorder = null;
                    }
                    finish(mine, chunks, rec.mimeType, (Date.now() - startedAt) / 1000);
                });
                // A recorder that fails (an encoding error) fires "error" before its "stop": nothing of it is sent.
                rec.addEventListener("error", () => {
                    if (mine === session) {
                        cancel();
                        window.gymToast?.(t("The recording stopped. Try again."));
                    }
                });
                rec.start();
                recorder = rec;
            } catch {
                release();
                fail(t("Couldn't start the microphone."));
                return;
            }
            show("recording", t("Listening. Tap the microphone to stop."), t("Your voice goes to an AI model through OpenRouter and isn't kept."));
            tick(startedAt);
            ticker = setInterval(() => tick(startedAt), 250);
            limit = setTimeout(stop, MAX_SECONDS * 1000);
        }

        // The recorder's "stop" event then releases the microphone and sends what was heard.
        function stop() {
            clearInterval(ticker);
            clearTimeout(limit);
            if (recorder && recorder.state !== "inactive") {
                show("working", t("Turning speech into text…"));
                recorder.stop();
            }
            recorder = null;
        }

        async function finish(mine, chunks, type, seconds) {
            if (mine !== session) {
                return;
            }
            if (seconds < MIN_SECONDS || chunks.length === 0) {
                fail(t("Didn't catch that. Try again."));
                return;
            }
            show("working", t("Turning speech into text…"));
            const controller = new AbortController();
            request = controller;
            try {
                const { wav, cut } = await toWav(new Blob(chunks, { type }));
                if (mine !== session) {
                    return;
                }
                const data = new FormData();
                data.append("audio", wav, "dictation.wav");
                const response = await fetch("/food/transcribe", {
                    method: "POST",
                    body: data,
                    headers: { "RequestVerificationToken": window.gymToken(), "HX-Request": "true" },
                    signal: controller.signal,
                });
                const body = await response.text();
                if (mine !== session) {
                    return;
                }
                // A session that ran out: sign in again and come back, as for htmx requests (site.js).
                if (response.status === 401) {
                    window.location.href = "/account/login?returnUrl=" + encodeURIComponent(window.location.pathname + window.location.search);
                    return;
                }
                if (!response.ok) {
                    // Only a validation message is plain text. Any other 400 (a stale antiforgery token) comes back as
                    // the HTML error page, which isn't for a toast.
                    const message = response.status === 400 && (response.headers.get("content-type") || "").toLowerCase().startsWith("text/plain") && body;
                    window.gymToast?.(response.status === 429 ? t("Too many recordings for now. Try again in a few minutes.")
                        : response.status === 413 ? t("Record up to a minute at a time.")
                        : message || t("Couldn't turn that into text. Try again or type it."));
                    return;
                }
                const max = field.maxLength > 0 ? field.maxLength : 1000;
                const whole = appendText(field.value, JSON.parse(body).text, Infinity);
                field.value = whole.slice(0, max);
                if (whole.length > max) {
                    window.gymToast?.(t("Not all of what you said fit in the text box."));
                } else if (cut) {
                    window.gymToast?.(t("Only the first minute was turned into text."));
                }
                // The typed suggestions and the card's height follow the text as if it was typed.
                field.dispatchEvent(new Event("input", { bubbles: true }));
            } catch (error) {
                if (error.name !== "AbortError" && mine === session) {
                    window.gymToast?.(t("Couldn't turn that into text. Try again or type it."));
                }
            } finally {
                if (request === controller) {
                    request = null;
                }
                if (mine === session) {
                    show("idle");
                }
            }
        }

        // Leaving the page drops a recording or a request on its way and releases the microphone at once. The recorder is
        // stopped here rather than through stop(), which would announce "Turning speech into text…" for nothing.
        function cancel() {
            session++;
            request?.abort();
            const rec = recorder;
            recorder = null;
            if (rec && rec.state !== "inactive") {
                rec.stop();
            }
            release();
            show("idle");
        }

        const onClick = () => {
            if (state === "idle") {
                start();
            } else if (state === "recording") {
                stop();
            }
        };
        const onConnection = () => {
            if (state === "idle") {
                show("idle");
            }
        };
        button.addEventListener("click", onClick);
        window.addEventListener("online", onConnection);
        window.addEventListener("offline", onConnection);
        window.addEventListener("pagehide", cancel);
        show("idle");
        return () => {
            cancel();
            button.removeEventListener("click", onClick);
            window.removeEventListener("online", onConnection);
            window.removeEventListener("offline", onConnection);
            window.removeEventListener("pagehide", cancel);
        };
    });
})();
