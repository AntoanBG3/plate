// Meal photos in a meal's add sheet and on the Type tab (SPEC 6.10): shrink the photo on the phone, send it with whatever is in the text box as a
// note, and open the Check foods page the server made from it. Nothing is logged until that page is saved.
window.gymModule("meal-photo", (root) => {
    "use strict";

    const SHRINK = { maxSide: 1600, quality: 0.8, maxBytes: 2 * 1024 * 1024, steps: [[1600, 0.6], [1200, 0.6]] };
    const input = root.querySelector("[data-photo]");
    const button = root.querySelector("[data-photo-button]");
    let request = null;

    function show() {
        const busy = request !== null;
        input.disabled = busy || !navigator.onLine;
        button.classList.toggle("is-disabled", input.disabled);
        root.classList.toggle("is-busy", busy);
        if (navigator.onLine) {
            button.removeAttribute("title");
        } else {
            button.title = t("Needs a connection");
        }
    }

    async function read(file) {
        const controller = new AbortController();
        request = controller;
        show();
        let next = null;
        try {
            let shot;
            try {
                shot = await window.gymImage.shrink(file, SHRINK);
            } catch {
                window.gymToast(t("Couldn't read that picture. Try another photo."));
                return;
            }
            if (request !== controller) {
                return;
            }
            const data = new FormData();
            data.append("photo", shot.blob, "meal.jpg");
            data.set("date", root.dataset.date);
            data.set("meal", root.dataset.meal);
            data.set("note", document.getElementById("text")?.value.trim() || "");
            const response = await fetch("/food/photo", {
                method: "POST",
                body: data,
                headers: { "RequestVerificationToken": window.gymToken(), "HX-Request": "true" },
                signal: controller.signal,
            });
            const body = await response.text();
            if (request !== controller) {
                return;
            }
            // A session that ran out: sign in again and come back, as for htmx requests (site.js).
            if (response.status === 401) {
                next = "/account/login?returnUrl=" + encodeURIComponent(window.location.pathname + window.location.search);
                return;
            }
            if (!response.ok) {
                // Only a validation message is plain text; any other 400 is the HTML error page, which isn't for a toast.
                const message = response.status === 400 && (response.headers.get("content-type") || "").toLowerCase().startsWith("text/plain") && body;
                window.gymToast(response.status === 429
                    ? t("Too many photos for now. Try again in a few minutes.")
                    : message || t("Couldn't read the photo. Try again or describe the meal in words."));
                return;
            }
            next = JSON.parse(body).url;
        } catch (error) {
            if (error.name !== "AbortError" && request === controller) {
                window.gymToast(t("Couldn't read the photo. Try again or describe the meal in words."));
            }
        } finally {
            // While the next page loads the button stays busy, so a second tap can't send the photo again.
            if (next) {
                window.location.href = next;
            } else if (request === controller) {
                request = null;
                show();
            }
        }
    }

    const onChange = () => {
        const file = input.files && input.files[0];
        input.value = "";
        if (file && !request) {
            read(file);
        }
    };
    // Also when the page comes back from the browser's back cache, where it was left busy.
    const onLeave = () => {
        request?.abort();
        request = null;
        show();
    };

    // Closing the add sheet gives the photo up, or its review would open on whoever went on to something else.
    const sheet = root.closest(".sheet");

    input.addEventListener("change", onChange);
    sheet?.addEventListener("sheet:close", onLeave);
    window.addEventListener("online", show);
    window.addEventListener("offline", show);
    window.addEventListener("pagehide", onLeave);
    show();
    root.hidden = false;
    return () => {
        onLeave();
        input.removeEventListener("change", onChange);
        sheet?.removeEventListener("sheet:close", onLeave);
        window.removeEventListener("online", show);
        window.removeEventListener("offline", show);
        window.removeEventListener("pagehide", onLeave);
    };
});
