// The setup chat (SPEC 6.4): shows the user's message at once while the server asks the model, keeps the newest
// message in view above the pinned text field, sends on Enter, and passes the phone's time zone with the summary.
window.gymModule("setup", (root) => {
    "use strict";

    const chat = root.querySelector("[data-chat]");
    // Messages sit above the pinned text field, so the newest is at the bottom of the page. Once the summary
    // follows the chat, the newest message is centred instead.
    const summary = root.querySelector("[data-setup-form]");
    function showNewest(smooth) {
        const last = chat && chat.lastElementChild;
        if (!last) {
            return;
        }
        if (summary) {
            last.scrollIntoView({ block: "center", behavior: smooth ? "smooth" : "auto" });
        } else {
            window.scrollTo({ top: document.documentElement.scrollHeight, behavior: smooth ? "smooth" : "auto" });
        }
    }
    requestAnimationFrame(() => showNewest(false));

    // Native validation can focus a radio without scrolling its visible control into view.
    const onInvalid = (event) => {
        const field = event.target;
        if (field.form?.matches("[data-setup-form]") && field.form.querySelector("input:invalid") === field) {
            const row = field.closest(".segmented, .choice-row, .field-row");
            requestAnimationFrame(() => row?.scrollIntoView({ block: "center" }));
        }
    };
    root.addEventListener("invalid", onInvalid, true);

    // Shows the user's message and a typing bubble at once; the server's page replaces both when the reply is in.
    // Without a reply the page stays, so both go and the text is back in the field.
    let undoEcho = null;
    function echo(text, clearField) {
        if (!chat || !text.trim()) {
            return;
        }
        const mine = document.createElement("p");
        mine.className = "msg from-me";
        mine.textContent = text.trim();
        const typing = document.createElement("p");
        typing.className = "msg from-app typing";
        typing.setAttribute("aria-hidden", "true");
        typing.innerHTML = "<i></i><i></i><i></i>";
        chat.append(mine, typing);
        const chips = root.querySelector(".reply-chips");
        if (chips) {
            chips.hidden = true;
        }
        // Clear the composer after nav.js has read FormData from the form.
        const clearTimer = clearField ? setTimeout(() => { clearField.value = ""; }) : 0;
        undoEcho = () => {
            undoEcho = null;
            if (clearTimer) {
                clearTimeout(clearTimer);
            }
            mine.remove();
            typing.remove();
            if (chips) {
                chips.hidden = false;
            }
            if (clearField && !clearField.value) {
                clearField.value = text;
            }
        };
        showNewest(true);
    }

    const onSubmit = (event) => {
        const form = event.target;
        if (form.matches("[data-composer]")) {
            const textarea = form.querySelector("textarea");
            echo(textarea.value, textarea);
        } else if (form.matches("[data-quick-reply]")) {
            echo(form.querySelector("input[name=text]").value, null);
        }
    };
    root.addEventListener("submit", onSubmit);
    const onUnsent = () => undoEcho?.();
    root.addEventListener("gym:unsent", onUnsent);

    const textarea = root.querySelector("[data-composer] textarea");
    const onKey = (event) => {
        if (event.key === "Enter" && !event.shiftKey && !event.isComposing && textarea.value.trim()) {
            event.preventDefault();
            textarea.form.requestSubmit();
        }
    };
    if (textarea) {
        textarea.addEventListener("keydown", onKey);
    }

    try {
        const zone = Intl.DateTimeFormat().resolvedOptions().timeZone;
        root.querySelectorAll("[data-time-zone]").forEach((input) => { input.value = zone || ""; });
    } catch (e) {
        // No Intl time zone: the profile keeps its own.
    }

    return () => {
        root.removeEventListener("invalid", onInvalid, true);
        root.removeEventListener("submit", onSubmit);
        root.removeEventListener("gym:unsent", onUnsent);
        if (textarea) {
            textarea.removeEventListener("keydown", onKey);
        }
    };
});
