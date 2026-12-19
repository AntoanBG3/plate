// Voice input on the Type tab (SPEC 6.7). The microphone opens a bar in the text box's place (cancel, the time, the
// microphone's level, stop, and stop and read) and records with MediaRecorder until stop or send is tapped or a minute has
// passed. The recording is then decoded and written here as 16 kHz mono 16-bit WAV: every speech-to-text model takes
// WAV, but not all take the WebM or MP4 browsers record. /food/transcribe answers with the words heard, which go into
// the text box on a line of their own for the user to check before "Read it", or straight to "Read it" after send.
// Nothing is sent before the user stops.
(function () {
    "use strict";

    const RATE = 16000;
    const MAX_SECONDS = 60;
    const MIN_SECONDS = 0.5;

    // The level bars: a quiet moment is a dot, a loud one a capsule up to BAR_MAX tall, one bar every SAMPLE_MS.
    const DOT = 3;
    const BAR_MAX = 12;
    const PITCH = DOT + 3;
    const SAMPLE_MS = 90;
    // Below QUIET_DB is a dot; LOUD_DB and over is the tallest bar (decibels of the signal's RMS, 0 being full scale).
    const QUIET_DB = -50;
    const LOUD_DB = -14;

    // The root mean square of a block of samples: how loud it is.
    function rms(samples) {
        let sum = 0;
        for (let i = 0; i < samples.length; i++) {
            sum += samples[i] * samples[i];
        }
        return samples.length ? Math.sqrt(sum / samples.length) : 0;
    }

    // How tall a bar is for a level, in CSS pixels. Loudness is heard on a log scale, and squaring the share of the
    // range keeps ordinary speech short, so only the louder syllables stand up, as in the bars of the phone's own apps.
    function barHeight(level) {
        if (!(level > 0)) {
            return DOT;
        }
        const share = Math.min(1, Math.max(0, (20 * Math.log10(level) - QUIET_DB) / (LOUD_DB - QUIET_DB)));
        return DOT + (BAR_MAX - DOT) * share * share;
    }

    // How many bars fit in a width: the first takes a dot's width, each further one a pitch.
    function barCount(width) {
        return width >= DOT ? Math.floor((width - DOT) / PITCH) + 1 : 0;
    }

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

    // The microphone's level as a row of bars on a canvas, newest on the right, gliding left as new ones come. An
    // AnalyserNode reads the recording's own stream; where there is no Web Audio, or motion is reduced, the row is a
    // still line of dots and the recording goes on as usual. prepare() runs in the tap, since Safari only lets an
    // AudioContext start inside one.
    function levelMeter(canvas) {
        const draw2d = canvas && canvas.getContext ? canvas.getContext("2d") : null;
        let audio = null;
        let analyser = null;
        let buffer = null;
        let frame = 0;
        let bars = [];
        let still = true;
        let last = 0;
        let stoppedAt = 0;
        let peak = 0;
        let width = 0;
        let height = 0;

        function measure() {
            if (!draw2d) {
                return;
            }
            const ratio = window.devicePixelRatio || 1;
            width = canvas.clientWidth;
            height = canvas.clientHeight;
            canvas.width = Math.round(width * ratio);
            canvas.height = Math.round(height * ratio);
            draw2d.setTransform(ratio, 0, 0, ratio, 0, 0);
        }

        // A capsule DOT wide, centred on the canvas's middle line; a dot when it is DOT tall.
        function capsule(x, tall) {
            const r = DOT / 2;
            const top = (height - tall) / 2;
            draw2d.beginPath();
            draw2d.arc(x + r, top + r, r, Math.PI, 0);
            draw2d.arc(x + r, top + tall - r, r, 0, Math.PI);
            draw2d.closePath();
            draw2d.fill();
        }

        function paint(now) {
            if (!draw2d || !width) {
                return;
            }
            draw2d.clearRect(0, 0, width, height);
            // The canvas's CSS colour, read each time so a theme that changes while recording (the phone's own, at
            // sunset) is followed.
            draw2d.fillStyle = getComputedStyle(canvas).color;
            const row = still ? Array(barCount(width)).fill(DOT) : bars;
            // Between two samples the row glides one pitch to the left, so it moves smoothly at any frame rate.
            const glide = still ? 0 : Math.min(1, Math.max(0, (now - last) / SAMPLE_MS));
            for (let i = 0; i < row.length; i++) {
                const x = width - DOT - (row.length - 1 - i + glide) * PITCH;
                if (x < -DOT) {
                    continue;
                }
                // Louder bars are brighter; the oldest fade out at the left end.
                const loud = (row[i] - DOT) / (BAR_MAX - DOT);
                draw2d.globalAlpha = (0.6 + 0.4 * loud) * Math.min(1, Math.max(0, (x + DOT) / (2 * PITCH)));
                capsule(x, row[i]);
            }
            draw2d.globalAlpha = 1;
        }

        function tick(now) {
            frame = requestAnimationFrame(tick);
            analyser.getFloatTimeDomainData(buffer);
            peak = Math.max(peak, rms(buffer));
            if (now - last >= SAMPLE_MS) {
                // A tab that was in the background starts again from now rather than catching up.
                last = now - last > SAMPLE_MS * 4 ? now : last + SAMPLE_MS;
                bars.push(barHeight(peak));
                peak = 0;
                const keep = barCount(width) + 2;
                if (bars.length > keep) {
                    bars.splice(0, bars.length - keep);
                }
            }
            paint(now);
        }

        function closeAudio() {
            if (audio) {
                audio.close().catch(() => {});
                audio = null;
                analyser = null;
            }
        }

        return {
            prepare() {
                const reduce = window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches;
                const Context = window.AudioContext || window.webkitAudioContext;
                closeAudio();
                if (reduce || !Context || !draw2d || !window.requestAnimationFrame) {
                    return;
                }
                try {
                    audio = new Context();
                    // Safari starts a context only inside the tap; listen() resumes it again once the stream is there.
                    audio.resume?.().catch(() => {});
                } catch {
                    audio = null;
                }
            },
            // Starts the bars on a recording's stream, once the bar is on screen and has a size.
            listen(stream) {
                measure();
                bars = [];
                peak = 0;
                still = true;
                if (audio) {
                    try {
                        const source = audio.createMediaStreamSource(stream);
                        analyser = audio.createAnalyser();
                        analyser.fftSize = 2048;
                        buffer = new Float32Array(analyser.fftSize);
                        source.connect(analyser);
                        audio.resume().catch(() => {});
                        still = false;
                        last = performance.now();
                        frame = requestAnimationFrame(tick);
                    } catch {
                        closeAudio();
                    }
                }
                paint(0);
            },
            // The bars hold where they are (while the words are turned into text) and the microphone is let go.
            freeze() {
                if (frame) {
                    cancelAnimationFrame(frame);
                    frame = 0;
                    stoppedAt = performance.now();
                }
                closeAudio();
            },
            resize() {
                measure();
                paint(frame ? performance.now() : stoppedAt);
            },
        };
    }

    window.gymVoice = { mixdown, resample, encodeWav, appendText, rms, barHeight, barCount };

    window.gymModule("voice", (card) => {
        const button = card.querySelector("[data-voice-toggle]");
        const bar = card.querySelector("[data-voice-bar]");
        const cancelButton = card.querySelector("[data-voice-cancel]");
        const stopButton = card.querySelector("[data-voice-stop]");
        const sendButton = card.querySelector("[data-voice-send]");
        const status = card.querySelector("[data-voice-status]");
        const time = card.querySelector("[data-voice-time]");
        const field = card.querySelector("textarea");
        const form = card.closest("form");
        const submit = form?.querySelector("button[type=submit]");
        // Safari has had all three since 14.5; older ones only have a prefixed, callback-style OfflineAudioContext.
        const canRecord = !!(navigator.mediaDevices && navigator.mediaDevices.getUserMedia && window.MediaRecorder && window.OfflineAudioContext);
        if (!button || !bar || !canRecord) {
            return undefined; // the microphone stays hidden
        }
        button.hidden = false;
        const meter = levelMeter(card.querySelector("[data-voice-wave]"));
        const resized = window.ResizeObserver ? new ResizeObserver(() => !bar.hidden && meter.resize()) : null;
        resized?.observe(bar);

        // idle, starting (asking for the microphone), recording or working (sending and waiting).
        let state = "idle";
        // What the stop was for: "check" puts the words in the box (stop, the minute's limit, a recording the browser
        // ended), "read" then sends the form as "Read it" does (send).
        let then = "check";
        // Each recording's number: one that was cancelled finds a newer number and drops what it was doing.
        let session = 0;
        let stream = null;
        let recorder = null;
        let ticker = null;
        let limit = null;
        let request = null;

        // The bar is open while recording and working; the text box and the microphone come back when it closes, and
        // focus goes to the text box then unless the page is being left or the form sent.
        function show(next, message, note, refocus = true) {
            const wasOpen = !bar.hidden;
            const open = next === "recording" || next === "working";
            // Stop or send, tapped from the keyboard, is about to be disabled: focus waits on cancel instead of the page.
            if (next === "working" && (document.activeElement === stopButton || document.activeElement === sendButton)) {
                cancelButton.focus?.();
            }
            state = next;
            bar.hidden = !open;
            field.hidden = open;
            button.hidden = open;
            card.classList.toggle("is-dictating", open);
            // "Read it" waits while the bar is open: the hidden text box can't take a required check, and a send mid
            // recording would leave the microphone on during the read.
            if (submit) {
                submit.disabled = open;
            }
            bar.classList.toggle("is-working", next === "working");
            stopButton.disabled = next !== "recording";
            sendButton.disabled = next !== "recording";
            stopButton.classList.toggle("is-busy", next === "working" && then === "check");
            sendButton.classList.toggle("is-busy", next === "working" && then === "read");
            button.disabled = next === "starting" || (next === "idle" && !navigator.onLine);
            if (!open) {
                time.textContent = "";
            }
            status.hidden = !message && !note;
            status.textContent = message || "";
            if (note) {
                const small = document.createElement("small");
                small.textContent = note;
                status.append(small);
            }
            if (open && !wasOpen) {
                stopButton.focus?.();
            } else if (!open && wasOpen && refocus) {
                field.focus?.();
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
            meter.freeze();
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
            then = "check";
            show("starting");
            meter.prepare();
            let own;
            try {
                own = await navigator.mediaDevices.getUserMedia({ audio: { channelCount: 1, echoCancellation: true, noiseSuppression: true, autoGainControl: true } });
            } catch (error) {
                if (mine === session) {
                    meter.freeze();
                    const refused = error && error.name === "NotAllowedError";
                    if (!refused) {
                        window.gymReport?.("microphone", error);
                    }
                    fail(refused ? t("Allow the microphone for this site to dictate.") : t("Couldn't start the microphone."));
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
                        meter.freeze();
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
            } catch (error) {
                window.gymReport?.("recorder-start", error);
                release();
                fail(t("Couldn't start the microphone."));
                return;
            }
            show("recording", "", t("Your voice goes to an AI model through OpenRouter and isn't kept."));
            meter.listen(own);
            tick(startedAt);
            ticker = setInterval(() => tick(startedAt), 250);
            limit = setTimeout(stop, MAX_SECONDS * 1000);
        }

        // The recorder's "stop" event then releases the microphone and sends what was heard.
        function stop() {
            clearInterval(ticker);
            clearTimeout(limit);
            meter.freeze();
            if (recorder && recorder.state !== "inactive") {
                show("working", t("Turning speech into text…"));
                try {
                    recorder.stop();
                } catch (error) {
                    // A recorder that can no longer stop (WebKit after an interruption) sends nothing.
                    window.gymReport?.("recorder-stop", error);
                    recorder = null;
                    session++;
                    release();
                    fail(t("The recording stopped. Try again."));
                    return;
                }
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
            // Send reads the words at once, but only when all of them are in the box: a cut is for the user to see first.
            let read = false;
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
                } else {
                    read = then === "read";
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
                    show("idle", "", "", !read);
                    // As a tap on "Read it": the form's own busy state and validation, and its page comes next.
                    if (read) {
                        form.requestSubmit(submit);
                    }
                }
            }
        }

        // Cancel, and leaving the page, drop a recording or a request on its way and release the microphone at once.
        // The recorder is stopped here rather than through stop(), which would announce "Turning speech into text…"
        // for nothing.
        function cancel(refocus = true) {
            session++;
            request?.abort();
            const rec = recorder;
            recorder = null;
            if (rec && rec.state !== "inactive") {
                try {
                    rec.stop();
                } catch {
                    // released below all the same
                }
            }
            release();
            show("idle", "", "", refocus);
        }

        const onClick = () => {
            if (state === "idle") {
                start();
            }
        };
        const onCancel = () => cancel();
        const onStop = () => {
            if (state === "recording") {
                then = "check";
                stop();
            }
        };
        const onSend = () => {
            if (state === "recording") {
                then = "read";
                stop();
            }
        };
        const onLeave = () => cancel(false);
        const onConnection = () => {
            if (state === "idle") {
                show("idle");
            }
        };
        button.addEventListener("click", onClick);
        cancelButton.addEventListener("click", onCancel);
        stopButton.addEventListener("click", onStop);
        sendButton.addEventListener("click", onSend);
        window.addEventListener("online", onConnection);
        window.addEventListener("offline", onConnection);
        window.addEventListener("pagehide", onLeave);
        show("idle");
        return () => {
            cancel(false);
            resized?.disconnect();
            button.removeEventListener("click", onClick);
            cancelButton.removeEventListener("click", onCancel);
            stopButton.removeEventListener("click", onStop);
            sendButton.removeEventListener("click", onSend);
            window.removeEventListener("online", onConnection);
            window.removeEventListener("offline", onConnection);
            window.removeEventListener("pagehide", onLeave);
        };
    });
})();
