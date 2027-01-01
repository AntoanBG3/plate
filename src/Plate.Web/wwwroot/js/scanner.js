// Barcode scanning on the Food add page (SPEC 7). Safari ships BarcodeDetector disabled, so this uses the
// barcode-detector ponyfill (ZXing-C++ in WebAssembly), served from this app rather than a CDN.
// The camera opens in a full-screen sheet without changing the URL, since a route change can stop the
// stream or re-prompt on iOS. Closing the sheet stops the camera. "Scan a barcode" looks the code up; the scan
// button beside a barcode field puts the code in that field instead. This module also runs the barcode field itself:
// the share row shows only once there is a barcode (SPEC 4).
// ZXing supplies the symbology for camera and label photos. Expand an explicitly detected UPC-E
// before handing it to forms that also accept ambiguous, manually typed EAN-8.
window.gymBarcodeDigits = ({ rawValue, format }) => {
    if (format !== "upc_e" || !/^[01]\d{7}$/.test(rawValue)) return rawValue;
    const [numberSystem, a, b, c, d, e, last, check] = rawValue;
    const body = last <= "2" ? a + b + last + "0000" + c + d + e
        : last === "3" ? a + b + c + "00000" + d + e
        : last === "4" ? a + b + c + d + "00000" + e
        : a + b + c + d + e + "0000" + last;
    return numberSystem + body + check;
};

window.gymModule("scanner", (root) => {
    "use strict";

    // The code whose shared food the user turned down ("No, it's different"), kept in the form so a label read or the
    // server honours it too (SPEC 7).
    function declinedCode(form) {
        return form?.querySelector("[data-known-declined] input[name=declinedBarcode]")?.value || "";
    }

    // Others find a shared food by its barcode, so the share choice shows only once there is one (SPEC 4). After
    // "No, it's different" the food stays private for that code, so the choice is hidden rather than offered again.
    function toggleShare(form) {
        const input = form && form.querySelector("[data-barcode-input]");
        if (!input) {
            return;
        }
        const digits = input.value.replace(/\D/g, "");
        const declined = declinedCode(form);
        if (declined && digits !== declined) {
            form.querySelector("[data-known-declined]")?.remove();
            const share = form.querySelector("input[type=checkbox][name=share]");
            if (share) share.checked = true;
        }
        const show = digits.length >= 8 && digits !== declinedCode(form);
        form.querySelectorAll("[data-share]").forEach((el) => { el.hidden = !show; });
    }

    function keepPrivate(form) {
        const share = form.querySelector("input[type=checkbox][name=share]");
        if (share) {
            share.checked = false;
        }
        toggleShare(form);
    }

    const onInput = (event) => {
        if (event.target.matches("[data-barcode-input]")) {
            toggleShare(event.target.closest("form"));
        }
    };
    document.addEventListener("input", onInput);

    // The food the app already has for this barcode, if any (SPEC 7). Only the latest check's answer is shown.
    let known = null;

    async function checkKnown(input) {
        const form = input.closest("form");
        const slot = form && form.querySelector("[data-known]");
        if (!slot) {
            return;
        }
        known?.abort();
        known = null;
        slot.replaceChildren();
        slot.hidden = true;
        const digits = input.value.replace(/\D/g, "");
        if (digits.length < 8 || !navigator.onLine) {
            return;
        }
        const controller = new AbortController();
        known = controller;
        try {
            const query = new URLSearchParams({ date: form.elements.date.value, meal: form.elements.meal.value, code: digits });
            const response = await fetch(`/food/barcode/known?${query}`, { headers: { "HX-Request": "true" }, signal: controller.signal });
            if (response.status !== 200) {
                return;
            }
            const card = new DOMParser().parseFromString(await response.text(), "text/html").querySelector("[data-known-food]");
            if (card && known === controller) {
                slot.replaceChildren(document.importNode(card, true));
                slot.hidden = false;
            }
        } catch {
            // Offline or replaced by a newer check: the form works without it.
        }
    }

    // "No, it's different": keep the manual entry and make sure it can be saved (SPEC 7).
    function reject(button) {
        const card = button.closest("[data-known-food]");
        const form = card.closest("form");
        const note = document.createElement("p");
        note.className = "section-footer";
        note.dataset.knownDeclined = "";
        note.textContent = card.dataset.rejectNote;
        if (card.dataset.own === "true") {
            card.replaceWith(note);
            const input = form.querySelector("[data-barcode-input]");
            input.value = "";
            input.dispatchEvent(new Event("input", { bubbles: true }));
            return;
        }
        // Sent with the form: the server keeps the food private for this code even if sharing comes back ticked.
        const code = document.createElement("input");
        code.type = "hidden";
        code.name = "declinedBarcode";
        // The field's own digits, as toggleShare and label.js compare them; the server normalises both sides.
        code.value = form.querySelector("[data-barcode-input]").value.replace(/\D/g, "");
        note.append(code);
        card.replaceWith(note);
        keepPrivate(form);
    }

    const onChange = (event) => {
        if (event.target.matches("[data-barcode-input]")) {
            checkKnown(event.target);
        }
    };
    const onRejectClick = (event) => {
        const button = event.target.closest("[data-known-reject]");
        if (button) {
            reject(button);
        }
    };
    // A label read redrew the form. A code the user already turned down stays private; any other is checked.
    const onLabelBarcode = (event) => {
        const input = event.target.querySelector("[data-barcode-input]");
        if (!input || !input.value) {
            return;
        }
        const form = input.closest("form");
        if (input.value.replace(/\D/g, "") === declinedCode(form)) {
            keepPrivate(form);
        } else {
            checkKnown(input);
        }
    };
    document.addEventListener("change", onChange);
    document.addEventListener("click", onRejectClick);
    document.addEventListener("label:barcode", onLabelBarcode);
    const offField = () => {
        known?.abort();
        document.removeEventListener("input", onInput);
        document.removeEventListener("change", onChange);
        document.removeEventListener("click", onRejectClick);
        document.removeEventListener("label:barcode", onLabelBarcode);
    };

    const api = window.BarcodeDetectionAPI;
    if (!api) {
        // The ponyfill didn't load, so neither the camera nor a photo can be read: say so instead of doing nothing.
        const onUnavailable = (event) => {
            if (event.target.closest("[data-start], [data-scan-into]")) {
                window.gymToast?.(t("Barcode scanning isn't available here. Type the digits instead."));
            }
        };
        document.addEventListener("click", onUnavailable);
        return () => {
            offField();
            document.removeEventListener("click", onUnavailable);
        };
    }

    api.prepareZXingModule({
        overrides: {
            locateFile: (path, prefix) => path.endsWith(".wasm") ? "/lib/barcode-detector/zxing_reader.wasm" : prefix + path,
        },
    });

    const detector = new api.BarcodeDetector({ formats: ["ean_13", "ean_8", "upc_a", "upc_e"] });
    // After a soft navigation (nav.js) the sheet's markup was parsed by DOMParser, and iOS keeps a <video> made
    // there black even while the camera runs. A video created in this document plays, however the page loaded.
    const video = document.createElement("video");
    video.muted = true;
    video.playsInline = true;
    video.hidden = true;
    root.querySelector("video").replaceWith(video);
    const status = root.querySelector("[data-status]");
    let stream = null;
    let timer = null;
    let generation = 0;
    // The field a found code goes into; null means look it up (the Barcode tab's main button).
    let target = null;

    function say(text) {
        status.textContent = text;
    }

    function stopTracks(media) {
        media.getTracks().forEach((track) => track.stop());
    }

    function stop() {
        generation++;
        clearInterval(timer);
        timer = null;
        if (stream) {
            stopTracks(stream);
            stream = null;
        }
        video.srcObject = null;
        video.hidden = true;
    }

    function found(code) {
        if (!/^\d{8,14}$/.test(code)) return false;
        stop();
        const field = target;
        if (field) {
            target = null;
            field.value = code;
            field.dispatchEvent(new Event("input", { bubbles: true }));
            field.dispatchEvent(new Event("change", { bubbles: true }));
            window.gymSheet.hide();
            return true;
        }
        const form = document.getElementById("barcode-form");
        say(t("Found {0}. Looking it up…", code));
        form.querySelector('input[name="code"]').value = code;
        // The product takes the scanner's place, so Back returns to the Barcode tab once.
        if (window.history?.state?.sheet === "scanner") {
            const url = new URL(form.action);
            url.search = new URLSearchParams(new FormData(form));
            location.replace(url);
        } else {
            form.requestSubmit();
        }
        return true;
    }

    async function open(field) {
        stop();
        const attempt = generation;
        target = field;
        if (!field) window.gymNav?.backCloses(root);
        window.gymSheet.show(root);
        say(t("Point the camera at the barcode."));
        if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
            say(t("This browser can't open the camera. Type the digits or take a photo instead."));
            return;
        }
        let acquired;
        try {
            acquired = await navigator.mediaDevices.getUserMedia({ video: { facingMode: { ideal: "environment" } }, audio: false });
        } catch (error) {
            if (attempt === generation) {
                // Saying no to the camera isn't an error; no camera, or one in use by another app, is.
                if (error.name === "NotAllowedError") {
                    say(t("Camera access was refused. Type the digits or take a photo instead."));
                } else {
                    window.gymReport?.("camera", error);
                    say(t("This browser can't open the camera. Type the digits or take a photo instead."));
                }
            }
            return;
        }
        if (attempt !== generation) {
            stopTracks(acquired);
            return;
        }

        stream = acquired;
        video.srcObject = stream;
        video.hidden = false;
        try {
            await video.play();
        } catch (error) {
            if (attempt === generation) {
                window.gymReport?.("camera-video", error);
                stop();
                say(t("This browser can't open the camera. Type the digits or take a photo instead."));
            }
            return;
        }
        if (attempt !== generation) {
            return;
        }

        let busy = false;
        timer = setInterval(async () => {
            if (attempt !== generation || busy || video.readyState < 2) {
                return;
            }
            busy = true;
            try {
                const codes = await detector.detect(video);
                if (attempt === generation && codes.length) {
                    found(window.gymBarcodeDigits(codes[0]));
                }
            } catch {
                // Frame not ready yet; try the next one.
            } finally {
                busy = false;
            }
        }, 250);
    }

    // Delegated: the manual form is replaced after a label photo (label.js), and its scan button with it.
    const onClick = (event) => {
        const button = event.target.closest("[data-start], [data-scan-into]");
        if (!button) {
            return;
        }
        open(button.matches("[data-scan-into]") ? button.closest(".field-row").querySelector("[data-barcode-input]") : null);
    };
    document.addEventListener("click", onClick);

    root.addEventListener("sheet:close", () => {
        stop();
        target = null;
    });

    root.querySelector("[data-photo]").addEventListener("change", async (event) => {
        const file = event.target.files && event.target.files[0];
        event.target.value = "";
        if (!file) {
            return;
        }
        const attempt = generation;
        say(t("Reading the photo…"));
        try {
            const codes = await detector.detect(await createImageBitmap(file));
            if (attempt === generation && (!codes.length || !found(window.gymBarcodeDigits(codes[0])))) {
                say(t("No barcode found in that photo. Try again closer, or type the digits."));
            }
        } catch {
            if (attempt === generation) say(t("Couldn't read that photo. Type the digits instead."));
        }
    });

    window.addEventListener("pagehide", stop);
    return () => {
        stop();
        offField();
        document.removeEventListener("click", onClick);
        window.removeEventListener("pagehide", stop);
    };
});
