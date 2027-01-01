// Passkey (Face ID / Touch ID) sign-in and registration. The server side is PasskeyController. Sign-in is
// usernameless: the login page also offers saved passkeys in the keyboard's autofill bar (conditional UI).
(function () {
    "use strict";

    window.gymModule("passkey-availability", (notice) => {
        notice.hidden = Boolean(window.PublicKeyCredential && navigator.credentials);
    });
    if (!window.PublicKeyCredential || !navigator.credentials) return;

    // base64url <-> ArrayBuffer, for browsers without PublicKeyCredential.parse*FromJSON and toJSON().
    function decode(s) {
        const b64 = s.replace(/-/g, "+").replace(/_/g, "/") + "=".repeat((4 - (s.length % 4)) % 4);
        return Uint8Array.from(atob(b64), (c) => c.charCodeAt(0)).buffer;
    }

    function encode(buffer) {
        let bin = "";
        new Uint8Array(buffer).forEach((b) => { bin += String.fromCharCode(b); });
        return btoa(bin).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
    }

    const withIds = (list) => (list || []).map((c) => Object.assign({}, c, { id: decode(c.id) }));

    function creationOptions(json) {
        if (PublicKeyCredential.parseCreationOptionsFromJSON) {
            return PublicKeyCredential.parseCreationOptionsFromJSON(json);
        }
        return Object.assign({}, json, {
            challenge: decode(json.challenge),
            user: Object.assign({}, json.user, { id: decode(json.user.id) }),
            excludeCredentials: withIds(json.excludeCredentials),
        });
    }

    function requestOptions(json) {
        if (PublicKeyCredential.parseRequestOptionsFromJSON) {
            return PublicKeyCredential.parseRequestOptionsFromJSON(json);
        }
        return Object.assign({}, json, { challenge: decode(json.challenge), allowCredentials: withIds(json.allowCredentials) });
    }

    function credentialJson(credential) {
        if (credential.toJSON) {
            return JSON.stringify(credential.toJSON());
        }
        const r = credential.response;
        const response = { clientDataJSON: encode(r.clientDataJSON) };
        if (r.attestationObject) {
            response.attestationObject = encode(r.attestationObject);
            response.transports = r.getTransports ? r.getTransports() : [];
        }
        if (r.authenticatorData) {
            response.authenticatorData = encode(r.authenticatorData);
            response.signature = encode(r.signature);
            response.userHandle = r.userHandle ? encode(r.userHandle) : null;
        }
        return JSON.stringify({
            id: credential.id,
            rawId: encode(credential.rawId),
            type: credential.type,
            authenticatorAttachment: credential.authenticatorAttachment || null,
            clientExtensionResults: credential.getClientExtensionResults ? credential.getClientExtensionResults() : {},
            response,
        });
    }

    async function post(url, body, signal) {
        const headers = { RequestVerificationToken: window.gymToken(), "HX-Request": "true" };
        if (body) {
            headers["Content-Type"] = "application/json";
        }
        const response = await fetch(url, { method: "POST", credentials: "same-origin", headers, body: body ? JSON.stringify(body) : undefined, signal });
        if (!response.ok) {
            if (response.status === 401) {
                location.href = "/account/login?returnUrl=" + encodeURIComponent(location.pathname + location.search);
            }
            const error = new Error(String(response.status));
            // The server's own words for what was wrong with the form (a wrong password).
            error.text = response.status === 400 ? await response.text() : "";
            throw error;
        }
        return response;
    }

    const cancelled = (e) => e && (e.name === "AbortError" || e.name === "NotAllowedError");

    // Asks for the password first (Security.cshtml). The sheet stays open after a wrong one or a closed Face ID.
    async function register(form) {
        const button = form.querySelector("[type=submit]");
        const password = form.querySelector("[name=password]").value;
        const wrong = form.querySelector("[data-passkey-error]");
        wrong.hidden = true;
        button.disabled = true;
        try {
            const options = await (await post("/account/passkey/creation-options", { password })).json();
            const credential = await navigator.credentials.create({ publicKey: creationOptions(options) });
            await post("/account/passkey/register", { credential: credentialJson(credential) });
            if (window.gymNav) {
                window.gymNav("/settings/security", { push: false, keepScroll: true });
            } else {
                window.gymSheet.hide();
                location.reload();
            }
        } catch (e) {
            if (e.text) {
                // In the sheet, not a toast, which would cover the button.
                wrong.textContent = e.text;
                wrong.hidden = false;
            } else if (!cancelled(e) && e.message !== "401") {
                window.gymToast(e.message === "429" ? t("Too many requests. Try again shortly.") : t("Couldn't add the passkey. Try again."));
            }
        } finally {
            button.disabled = false;
        }
    }

    let pending = null;

    async function signIn(conditional) {
        if (pending) {
            pending.abort();
        }
        const abort = new AbortController();
        pending = abort;
        try {
            const options = await (await post("/account/passkey/request-options", null, abort.signal)).json();
            const credential = await navigator.credentials.get({
                publicKey: requestOptions(options),
                mediation: conditional ? "conditional" : "optional",
                signal: abort.signal,
            });
            const returnUrl = new URLSearchParams(location.search).get("returnUrl")
                || document.querySelector('input[name="returnUrl"]')?.value;
            const result = await (await post("/account/passkey/login", { credential: credentialJson(credential), returnUrl })).json();
            location.href = result.redirect;
        } catch (e) {
            if (!conditional && !abort.signal.aborted && !cancelled(e) && e.message !== "401") {
                window.gymToast(e.message === "423" ? t("This account is temporarily locked. Try again later.")
                    : e.message === "429" ? t("Too many requests. Try again shortly.")
                    : t("That passkey didn't work. Try again or use your password."));
            }
        }
    }

    // The admin area's unlock (SPEC 12): one of this account's own passkeys, with Face ID or Touch ID. `unless` says
    // when the server needs none: "unlocked" while the area is open, "confirmed" while one was used minutes ago.
    async function askAdmin(unless, returnUrl, signal) {
        const asked = await post("/admin/unlock/options" + (unless ? "?unless=" + unless : ""), null, signal);
        if (asked.status === 204) {
            return null;
        }
        const options = requestOptions(await asked.json());
        const shown = performance.now();
        const credential = await navigator.credentials.get({ publicKey: options, signal }).catch((e) => {
            // Sooner than anyone could close the sheet: the browser wants a tap right before it.
            throw e.name === "NotAllowedError" && performance.now() - shown < 400 ? new Error("refused") : e;
        });
        return (await post("/admin/unlock", { credential: credentialJson(credential), returnUrl }, signal)).json();
    }

    function unlockFailed(e) {
        if (!cancelled(e) && e.message !== "401") {
            window.gymToast(e.message === "429" ? t("Too many requests. Try again shortly.")
                : e instanceof TypeError ? t("Couldn't reach the server. Try again with signal.")
                : t("That passkey didn't work. Try again."));
        }
    }

    // The unlock page asks as it opens. Where the browser wants a tap first, nothing is said and the button is there.
    window.gymModule("passkey-unlock", (button) => {
        const abort = new AbortController();
        const unlock = async (tapped) => {
            button.disabled = true;
            try {
                const returnUrl = new URLSearchParams(location.search).get("returnUrl");
                const result = await askAdmin(null, returnUrl, abort.signal);
                // Back leads to the page before the unlock page, not to it.
                location.replace(result.redirect);
            } catch (e) {
                if (tapped || e.message !== "refused") {
                    unlockFailed(e);
                }
                button.disabled = false;
            }
        };
        button.hidden = false;
        button.addEventListener("click", () => unlock(true));
        if (!document.hidden) {
            unlock(false);
        }
        return () => abort.abort();
    });

    // Links and forms marked data-passkey ask at the tap and then go on, so nothing typed is lost: "unlocked" on the
    // way into the admin area, "confirmed" before what could do harm. The server checks both by itself; without this
    // script (or without passkeys in the browser) it answers with the unlock page.
    let asking = false;

    async function askFirst(el, event, again) {
        if (el.dataset.passkeyDone === "true") {
            delete el.dataset.passkeyDone;
            return;
        }
        event.preventDefault();
        event.stopImmediatePropagation();
        if (asking) {
            return;
        }
        asking = true;
        const entering = el.dataset.passkey === "unlocked";
        // Leaving the page ends the question: its answer belongs to nothing on the next one.
        const abort = new AbortController();
        const leave = () => abort.abort();
        document.addEventListener("gym:beforeswap", leave);
        try {
            await askAdmin(el.dataset.passkey, null, abort.signal);
        } catch (e) {
            if (abort.signal.aborted) {
                return;
            }
            if (e.message === "409" || e.message === "refused") {
                // No passkey on the account, or a browser that wants another tap: the page explains, or has a button.
                const here = entering ? new URL(el.href) : location;
                location.href = "/admin/unlock?returnUrl=" + encodeURIComponent(here.pathname + here.search);
            } else if (entering && !cancelled(e) && !["400", "401", "429"].includes(e.message)) {
                // Cloudflare's session is over (its redirect fails the fetch), or the area is closed: only a page shows which.
                location.href = el.href;
            } else if (e instanceof TypeError && el.tagName === "A") {
                // The same on a page with nothing typed: loading it again brings Cloudflare's login, and then it back.
                location.reload();
            } else {
                unlockFailed(e);
            }
            return;
        } finally {
            document.removeEventListener("gym:beforeswap", leave);
            asking = false;
        }
        if (el.isConnected) {
            el.dataset.passkeyDone = "true";
            again();
            // Both are read as the event is sent. A form with a field that became invalid sends none.
            delete el.dataset.passkeyDone;
            delete el.dataset.confirmed;
        }
    }

    document.addEventListener("click", (event) => {
        const link = event.target.closest("a[data-passkey]");
        if (link && !event.button && !event.metaKey && !event.ctrlKey && !event.shiftKey && !event.altKey) {
            askFirst(link, event, () => link.click());
        }
    }, true);

    // After site.js's confirmation, which is also a capture listener and comes first: the sheet's answer stands.
    document.addEventListener("submit", (event) => {
        const form = event.target.closest("form[data-passkey]");
        if (form) {
            const submitter = event.submitter;
            askFirst(form, event, () => {
                if (form.dataset.confirm) {
                    form.dataset.confirmed = "true";
                }
                form.requestSubmit(submitter && submitter.form === form ? submitter : undefined);
            });
        }
    }, true);

    window.gymModule("passkey-add", (button) => {
        button.hidden = false;
        const row = button.closest("[data-passkey-row]");
        if (row) row.hidden = false;
    });

    window.gymModule("passkey-form", (form) => {
        form.addEventListener("submit", (event) => {
            event.preventDefault();
            register(form);
        });
        form.closest(".sheet").addEventListener("sheet:close", () => {
            form.reset();
            form.querySelector("[data-passkey-error]").hidden = true;
        });
    });

    window.gymModule("passkey-login", (button) => {
        // Signing in with the password ends the waiting passkey request, or keeps it from starting (the availability
        // check is asynchronous): its options request would otherwise reach the server after the sign-in, be refused
        // (the anti-forgery token is the signed-out user's) and say the passkey didn't work.
        let stopped = false;
        const form = button.closest("main") && button.closest("main").querySelector("form");
        const stop = () => {
            stopped = true;
            if (pending) {
                pending.abort();
            }
        };
        button.hidden = false;
        button.addEventListener("click", () => signIn(false));
        if (PublicKeyCredential.isConditionalMediationAvailable) {
            PublicKeyCredential.isConditionalMediationAvailable().then((available) => {
                if (available && !stopped) {
                    signIn(true);
                }
            }).catch(() => {});
        }
        if (form) {
            form.addEventListener("submit", stop);
        }
        return () => {
            stop();
            if (form) {
                form.removeEventListener("submit", stop);
            }
        };
    });
})();
