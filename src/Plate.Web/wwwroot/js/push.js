// Notifications (SPEC 6.9): turning them on for this browser at /settings/notifications, and the "rest over" alert that
// the server sends while the phone is locked. sw.js shows them.
(function () {
    "use strict";

    const owner = document.documentElement.dataset.userId || "";
    // The address this browser was subscribed with, per account. It is there only while the account wants notifications
    // here, so signing in with another account on the same phone doesn't turn them on for it.
    const KEY = "plate.push." + encodeURIComponent(owner);
    const CHECKED = "plate.push.checked." + encodeURIComponent(owner);
    // "Not now" on the Today card, a refusal, or turning notifications off here: the card isn't shown again.
    const DISMISSED = "plate.push.card.dismissed." + encodeURIComponent(owner);
    const supported = "serviceWorker" in navigator && "PushManager" in window && "Notification" in window;

    const get = (store, key) => {
        try {
            return store().getItem(key);
        } catch {
            return null;
        }
    };
    const set = (store, key, value) => {
        try {
            if (value === null) {
                store().removeItem(key);
            } else {
                store().setItem(key, value);
            }
        } catch {
            // No storage: notifications then look off here after a reload, and can be turned on again.
        }
    };
    const local = () => localStorage;
    const session = () => sessionStorage;

    const post = (path, fields, options) => fetch(path, {
        method: "POST",
        headers: { RequestVerificationToken: window.gymToken(), "HX-Request": "true" },
        body: new URLSearchParams(fields),
        ...options,
    });

    async function subscription() {
        if (!supported || Notification.permission !== "granted") {
            return null;
        }
        const registration = await navigator.serviceWorker.ready;
        return registration.pushManager.getSubscription();
    }

    async function send(sub) {
        const keys = sub.toJSON().keys;
        return post("/push/subscribe", { endpoint: sub.endpoint, p256dh: keys.p256dh, auth: keys.auth });
    }

    // Signed out, here or by "Log out everywhere" on another device: whoever signs in next is told of again.
    function forgetChecks() {
        try {
            Object.keys(sessionStorage).filter((key) => key.startsWith("plate.push.checked.")).forEach((key) => sessionStorage.removeItem(key));
        } catch {
            // No storage, nothing to forget.
        }
    }

    // Browsers now and then give a subscription a new address, and the server forgets one after "Log out everywhere".
    // Once per start of the app the server is told the current one; it writes only when something changed.
    async function refresh() {
        if (!owner) {
            forgetChecks();
            return;
        }
        if (!get(local, KEY) || get(session, CHECKED)) {
            return;
        }
        const sub = await subscription();
        if (!sub) {
            set(local, KEY, null);
            return;
        }
        const response = await send(sub);
        if (response.ok) {
            set(local, KEY, sub.endpoint);
            set(session, CHECKED, "1");
        }
    }

    const bytes = (base64url) => Uint8Array.from(atob(base64url.replace(/-/g, "+").replace(/_/g, "/")), (c) => c.charCodeAt(0));
    const same = (a, b) => a.length === b.length && a.every((value, i) => value === b[i]);

    async function turnOn(key) {
        // First, while the tap still counts: browsers ask only in answer to one.
        const permission = await Notification.requestPermission();
        if (permission !== "granted") {
            return false;
        }
        const registration = await navigator.serviceWorker.ready;
        const serverKey = bytes(key);
        let sub = await registration.pushManager.getSubscription();
        const usedKey = sub?.options?.applicationServerKey;
        if (sub && usedKey && !same(new Uint8Array(usedKey), serverKey)) {
            await sub.unsubscribe(); // made for a key the server no longer has
            sub = null;
        }
        sub = sub || await registration.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: serverKey });
        const response = await send(sub);
        if (!response.ok) {
            throw new Error("subscribe answered " + response.status);
        }
        set(local, KEY, sub.endpoint);
        set(session, CHECKED, "1");
        return true;
    }

    async function turnOff() {
        const sub = await subscription();
        const endpoint = sub?.endpoint || get(local, KEY);
        set(local, KEY, null);
        await sub?.unsubscribe();
        // Without signal the server finds out at its next message: the push service answers that the browser is gone.
        await post("/push/unsubscribe", { endpoint: endpoint || "" }).catch(() => {});
    }

    window.gymModule("push", (el) => {
        const toggle = el.querySelector("[data-push-switch]");
        const test = el.querySelector("[data-push-test]");
        const off = el.querySelector("[data-push-off]");
        const show = (state) => el.querySelectorAll("[data-push-state]").forEach((part) => {
            part.hidden = part.dataset.pushState !== state;
        });
        const draw = (on) => {
            toggle.checked = on;
            test.hidden = !on;
            off.hidden = on;
            show(on || Notification.permission !== "denied" ? "ready" : "denied");
        };
        if (!supported) {
            show(/^(ios|in-app)/.test(window.gymPlatform?.() || "") ? "install" : "unsupported");
            return;
        }

        draw(false);
        subscription().then((sub) => draw(!!sub && !!get(local, KEY))).catch(() => {});

        const change = async () => {
            const on = toggle.checked;
            toggle.disabled = true;
            try {
                if (on) {
                    draw(await turnOn(el.dataset.key));
                } else {
                    await turnOff();
                    set(local, DISMISSED, "1"); // a choice, so Today doesn't suggest it
                    draw(false);
                }
            } catch (error) {
                draw(!on);
                window.gymToast(t("Couldn't turn notifications on. Try again."));
                window.gymReport?.("push", error);
            } finally {
                toggle.disabled = false;
            }
        };
        const button = test.querySelector("button");
        const sendTest = async () => {
            button.disabled = true;
            try {
                const response = await post("/push/test", { endpoint: get(local, KEY) || "" });
                window.gymToast(response.ok ? t("Sent. It should show in a moment.")
                    : response.status === 400 ? await response.text() : t("Couldn't reach the server. Try again with signal."));
            } catch {
                window.gymToast(t("Couldn't reach the server. Try again with signal."));
            } finally {
                button.disabled = false;
            }
        };
        toggle.addEventListener("change", change);
        button.addEventListener("click", sendTest);
    });

    // The Today card for people who don't know there are notifications: on phones and in the installed app, where they can
    // be turned on and aren't. One suggestion at a time, so it waits for the Add to Home Screen card to go.
    window.gymModule("push-card", (card) => {
        const here = ["standalone", "android"].includes(window.gymPlatform?.() || "");
        if (!supported || !here || window.gymInstallOffered?.() || Notification.permission === "denied"
            || get(local, KEY) || get(local, DISMISSED)) {
            card.hidden = true;
            return;
        }
        card.hidden = false;
        const on = card.querySelector("[data-push-on]");
        const no = card.querySelector("[data-push-dismiss]");
        const dismiss = () => {
            set(local, DISMISSED, "1");
            card.hidden = true;
        };
        const accept = async () => {
            on.disabled = no.disabled = true; // "Not now" can't take back what is on its way
            try {
                if (!await turnOn(card.dataset.key)) {
                    dismiss();
                    return;
                }
                card.hidden = true;
                // The weigh-in reminder is off until chosen, and is on that page.
                const page = "/settings/notifications";
                window.gymNav ? window.gymNav(page) : (location.href = page);
            } catch (error) {
                window.gymToast(t("Couldn't turn notifications on. Try again."));
                window.gymReport?.("push", error);
            } finally {
                on.disabled = no.disabled = false;
            }
        };
        on.addEventListener("click", accept);
        no.addEventListener("click", dismiss);
    });

    // ---- rest over (session.js calls these) ----
    // Only the last wish counts, and requests go one after another, so a skipped rest can't overtake its start.

    let wish = null; // { sessionId, end, next }, or null for no alert
    let told; // the wish the server knows, null for none; undefined after a load, when that isn't known
    let line = Promise.resolve();

    function tell() {
        line = line.then(async () => {
            const now = wish;
            const { sessionId = 0, end = null, next = "" } = now || {};
            const endpoint = get(local, KEY);
            const known = now && told ? told.end === end && told.next === next : told === now;
            if (known || !endpoint || !supported || Notification.permission !== "granted") {
                return;
            }
            const seconds = end === null ? 0 : Math.round((end - Date.now()) / 1000);
            if (end !== null && seconds < 1) {
                return;
            }
            // keepalive: locking the phone right after a set must not take the request with it.
            const response = await post("/push/rest", { endpoint, sessionId, seconds, next }, { keepalive: true, signal: AbortSignal.timeout(8000) });
            told = response.ok ? now : undefined;
        }).catch(() => {
            told = undefined; // no signal: the next change, or locking the phone, tries again
        });
        return line;
    }

    window.gymRestAlert = {
        // `next` is what to do then, as the rest sheet says it.
        set(sessionId, end, next) {
            wish = { sessionId, end, next };
            return tell();
        },
        clear() {
            wish = null;
            return tell();
        },
    };

    // Back in the app, an alert that was shown for a rest has done its work.
    async function tidy() {
        if (document.visibilityState !== "visible" || !supported || !get(local, KEY)) {
            return;
        }
        const registration = await navigator.serviceWorker.ready;
        (await registration.getNotifications({ tag: "rest" })).forEach((n) => n.close());
    }
    document.addEventListener("visibilitychange", () => tidy().catch(() => {}));

    // Logging out stops the notifications of this account here; the server takes the address from the form.
    document.addEventListener("submit", (event) => {
        if (!event.target.matches?.('form[action="/account/logout"], form[action="/settings/logout-everywhere"]')) {
            return;
        }
        // "Log out everywhere" gets here only once it is confirmed (site.js stops the first submit).
        const field = event.target.elements.pushEndpoint;
        if (field) {
            field.value = get(local, KEY) || "";
        }
        // Forgotten here too, or the switch would look on after signing in again, with nothing arriving.
        set(local, KEY, null);
        set(session, CHECKED, null);
    }, true);

    refresh().catch(() => {});
})();
