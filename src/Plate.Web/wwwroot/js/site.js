// Shows htmx failures as a toast instead of failing silently, registers the service worker,
// and keeps the live per-portion totals on the food forms up to date.
(function () {
    "use strict";

    const decimal = (value) => Number(String(value ?? "").trim().replace(",", "."));

    // Optional content loaded in the background (the weekly summary) just disappears when it can't load.
    const quiet = (event) => {
        const el = event.target.closest && event.target.closest("[data-quiet-on-error]");
        if (el) {
            el.remove();
            return true;
        }
        return false;
    };

    // What to say about a refused request. Only a validation message is plain text; a stale antiforgery token gets the
    // HTML error page, which isn't for a toast.
    const refusal = (status, type, text) =>
        status === 400 && text && !(type || "").startsWith("text/html") ? text : t("Something went wrong ({0}). Try again.", status);

    document.body.addEventListener("htmx:responseError", (event) => {
        if (quiet(event)) {
            return;
        }
        const xhr = event.detail.xhr;
        if (xhr.status === 401 || xhr.responseURL.includes("/account/login")) {
            window.location.href = "/account/login?returnUrl=" + encodeURIComponent(window.location.pathname);
            return;
        }
        if (xhr.status >= 400 && xhr.status < 500 && xhr.status !== 429 && event.detail.elt.matches?.("form[data-autosave]")) {
            return; // shown under the field (the autosave handlers below)
        }
        window.gymToast(refusal(xhr.status, xhr.getResponseHeader("content-type"), xhr.responseText));
    });

    document.body.addEventListener("htmx:sendError", (event) => {
        if (quiet(event)) {
            return;
        }
        window.gymToast(event.detail.requestConfig?.verb === "get" ? t("Couldn't load the page.") : t("Couldn't load the page. That change may have been saved. Check before trying again."));
    });

    // A poll that fails (the admin area's eval progress, when the Cloudflare Access session has run out) reloads the
    // page, so the browser follows Access's login instead of polling into the void.
    for (const name of ["htmx:sendError", "htmx:responseError"]) {
        document.body.addEventListener(name, (event) => {
            if (event.target.closest && event.target.closest("[data-reload-on-error]")) {
                location.reload();
            }
        });
    }

    // Settings that apply as soon as they change. A theme change shows at once, then saves: a crossfade between the
    // two themes passed through a muddy grey with doubled text (Phase 11), so there is none.
    document.addEventListener("change", (event) => {
        const form = event.target.closest("form[data-autosubmit]");
        if (!form) {
            return;
        }
        const theme = event.target.dataset.themePreview;
        if (theme) {
            document.documentElement.dataset.theme = theme;
        }
        if (form.hasAttribute("data-soft-get") && window.gymNav) {
            const url = new URL(form.action);
            url.search = new URLSearchParams(new FormData(form)).toString();
            window.gymNav(url.href, { keepScroll: true });
        } else {
            form.requestSubmit();
        }
    });

    // A search with its own button shows its results in place too; what was left empty stays out of the address.
    document.addEventListener("submit", (event) => {
        const form = event.target;
        if (event.defaultPrevented || !form.matches("form[method=get][data-soft-get]:not([data-autosubmit])") || !window.gymNav) {
            return;
        }
        event.preventDefault();
        const url = new URL(form.action);
        url.search = new URLSearchParams(Array.from(new FormData(form)).filter(([, value]) => value !== "")).toString();
        window.gymNav(url.href);
    });

    // Destructive and final forms ask first, in the app's own sheet (SPEC 7). Capture phase, so it runs before the busy
    // state and soft navigation; once confirmed, the form is sent again with the same button and goes through.
    // data-confirm-action labels the button (else the form's own button text); data-confirm-style="primary" for an
    // action that isn't destructive (Finish). Finish says how many planned sets aren't logged.
    function confirmText(form) {
        if (form.dataset.confirmUnloggedMany) {
            const blank = document.querySelectorAll(".rows.working form[data-log-set]:not(.pending)").length;
            if (blank === 1) {
                return form.dataset.confirmUnloggedOne;
            }
            if (blank > 1) {
                return form.dataset.confirmUnloggedMany.replace("{0}", String(blank));
            }
        }
        return form.dataset.confirm;
    }

    document.addEventListener("submit", (event) => {
        const form = event.target.closest("form[data-confirm]");
        if (!form) {
            return;
        }
        if (form.dataset.confirmed === "true") {
            delete form.dataset.confirmed;
            return;
        }
        event.preventDefault();
        event.stopImmediatePropagation();
        const sheet = document.getElementById("confirm-sheet");
        const submitter = event.submitter;
        sheet.querySelector("[data-confirm-text]").textContent = confirmText(form);
        const yes = sheet.querySelector("[data-confirm-yes]");
        yes.textContent = form.dataset.confirmAction || (submitter && submitter.textContent.trim()) || t("OK");
        yes.className = "btn btn-block " + (form.dataset.confirmStyle === "primary" ? "btn-primary" : "btn-destructive");
        yes.onclick = () => {
            yes.onclick = null;
            window.gymSheet.hide();
            form.dataset.confirmed = "true";
            form.requestSubmit(submitter && submitter.form === form ? submitter : undefined);
        };
        window.gymSheet.show(sheet, submitter || document.activeElement);
    }, true);

    // ---- forms that save on change (SPEC 7: logged sets, template exercises, Settings) ----
    // A form with data-autosave and hx-post sends itself on change (its hx-trigger). It is "dirty" from the first
    // keystroke until its request starts, "saving" while it runs and "unsaved" when that failed; the server marks the
    // form it sends back as saved. What is still dirty is sent before the page is left, and failures retry on reconnect.

    const AUTOSAVE = "form[data-autosave]";

    // A long form (Settings, data-status-near) keeps one status line and one error, shown under the card holding the
    // field that changed (or the one that is missing), not at the bottom of the page. A card's footnote stays with it.
    const showNear = (form, field) => {
        const card = field && field.closest(".list");
        if (form.hasAttribute("data-status-near") && card) {
            const note = card.nextElementSibling;
            (note && note.matches(".section-footer") ? note : card).after(form.querySelector(".autosave-status"), form.querySelector("[data-autosave-error]"));
        }
    };
    const showError = (form, field, message) => {
        const error = form.querySelector("[data-autosave-error]");
        if (!error) {
            window.gymToast(message);
            return;
        }
        showNear(form, field);
        error.querySelector("span").textContent = message;
        error.hidden = false;
        form.classList.remove("is-saving", "is-saved", "is-unsaved");
        form.classList.add("has-error");
    };

    for (const name of ["input", "change"]) {
        document.addEventListener(name, (event) => {
            const form = event.target.closest(AUTOSAVE);
            if (form) {
                form.gymChanged = event.target;
                form.classList.add("is-dirty");
                form.classList.remove("is-saved", "is-unsaved");
            }
        });
    }
    document.body.addEventListener("htmx:beforeRequest", (event) => {
        const form = event.detail.elt;
        if (form.matches && form.matches(AUTOSAVE)) {
            showNear(form, form.gymChanged);
            const error = form.querySelector("[data-autosave-error]");
            if (error) {
                error.hidden = true;
            }
            form.classList.remove("is-dirty", "is-unsaved", "has-error");
            form.classList.add("is-saving");
            form.gymSaveRequest = new Promise(resolve => event.detail.xhr.addEventListener("loadend", resolve, { once: true }));
        }
    });
    const markSaved = (form) => {
        form.classList.add("is-saved");
        const status = form.querySelector(".set-save, .autosave-status");
        const clear = () => form.classList.remove("is-saved");
        if (status) {
            status.addEventListener("animationend", clear, { once: true });
        }
        clearTimeout(form.gymSavedTimer);
        form.gymSavedTimer = setTimeout(clear, 2600);
    };
    // Save status follows the request without replacing fields the user may still be editing.
    document.body.addEventListener("htmx:afterRequest", (event) => {
        const form = event.detail.elt;
        if (event.detail.successful && form.matches && form.matches(AUTOSAVE) && form.getAttribute("hx-swap") === "none") {
            form.classList.remove("is-saving");
            if (!form.classList.contains("is-dirty")) {
                markSaved(form);
                if (form.matches("[data-day-form]")) {
                    const heading = document.querySelector("[data-day-note]");
                    if (heading) {
                        heading.textContent = form.elements.note.value.trim();
                        heading.hidden = !heading.textContent;
                    }
                }
            }
        }
    });
    // A field the browser refuses (a required rate left empty) stops the save; say which, under it.
    document.body.addEventListener("htmx:validation:halted", (event) => {
        const form = event.detail.elt;
        const first = event.detail.errors && event.detail.errors[0];
        if (form.matches && form.matches(AUTOSAVE) && first) {
            // The app's own words where a field has them (data-missing), else the browser's.
            if (first.elt.name === "targetRatePercentPerWeek" && first.validity.valueMissing && form.gymChanged?.name === "goal") {
                first.elt.focus();
                return;
            }
            showError(form, first.elt, (first.validity.valueMissing && first.elt.dataset.missing) || first.message);
        }
    });
    for (const name of ["htmx:responseError", "htmx:sendError"]) {
        document.body.addEventListener(name, (event) => {
            const form = event.detail.elt;
            if (!(form.matches && form.matches(AUTOSAVE))) {
                return;
            }
            // A refused value isn't retried on reconnect: it would only be refused again.
            const xhr = event.detail.xhr;
            form.classList.remove("is-saving");
            if (name === "htmx:responseError" && xhr.status >= 400 && xhr.status < 500 && xhr.status !== 429) {
                if (!form.classList.contains("is-dirty")) {
                    showError(form, form.gymChanged, refusal(xhr.status, xhr.getResponseHeader("content-type"), xhr.responseText));
                }
                return;
            }
            form.classList.add("is-unsaved");
        });
    }

    function sendNow(form) {
        if (!form.checkValidity()) return Promise.resolve();
        form.classList.remove("is-dirty", "is-unsaved");
        form.classList.add("is-saving");
        const body = new URLSearchParams(new FormData(form));
        return fetch(form.getAttribute("hx-post"), {
            method: "POST",
            credentials: "same-origin",
            // Survives the page going away (the app closed, or a full load).
            keepalive: true,
            headers: {
                "Content-Type": "application/x-www-form-urlencoded",
                "RequestVerificationToken": window.gymToken(),
                "HX-Request": "true",
            },
            body,
        }).then(async response => {
            if (form.classList.contains("is-dirty")) return;
            if (response.ok) {
                form.classList.remove("has-error", "is-unsaved");
                const error = form.querySelector("[data-autosave-error]");
                if (error) error.hidden = true;
                markSaved(form);
            } else if (response.status >= 500 || response.status === 429) {
                form.classList.add("is-unsaved");
            } else if (response.status === 401) {
                window.location.href = "/account/login?returnUrl=" + encodeURIComponent(window.location.pathname);
            } else {
                showError(form, form.gymChanged, refusal(response.status, response.headers.get("content-type"), await response.text()));
            }
        }).catch(() => form.classList.add("is-unsaved")).finally(() => form.classList.remove("is-saving"));
    }

    // nav.js awaits this before it leaves the page; at most 3 seconds, so a dead connection never traps the user.
    window.gymFlushEdits = () => {
        const forms = Array.from(document.querySelectorAll(AUTOSAVE + ".is-dirty, " + AUTOSAVE + ".is-saving, " + AUTOSAVE + ".is-unsaved"));
        if (forms.length === 0) return Promise.resolve();
        const sent = Promise.allSettled(forms.map(async form => {
            await form.gymSaveRequest;
            if (form.isConnected && form.matches(".is-dirty, .is-unsaved")) await sendNow(form);
        }));
        return Promise.race([sent, new Promise((resolve) => setTimeout(resolve, 3000))]);
    };
    window.addEventListener("pagehide", () => {
        document.querySelectorAll(AUTOSAVE + ".is-dirty, " + AUTOSAVE + ".is-unsaved").forEach((form) => sendNow(form).catch(() => {}));
    });

    function retryUnsaved() {
        if (window.htmx) {
            document.querySelectorAll(AUTOSAVE + ".is-unsaved").forEach((form) => window.htmx.trigger(form, "submit"));
        }
    }
    window.addEventListener("online", retryUnsaved);
    document.addEventListener("visibilitychange", () => {
        if (document.visibilityState === "visible") {
            retryUnsaved();
        }
    });

    // ---- exercise picker: tick several, add them in the order ticked (Phase 11) ----

    document.addEventListener("change", (event) => {
        const box = event.target.closest("form[data-pick-multi] input[name='exerciseIds']");
        if (!box) {
            return;
        }
        const form = box.form;
        const order = (form.dataset.order || "").split(",").filter((id) => id && id !== box.value);
        if (box.checked) {
            order.push(box.value);
        }
        form.dataset.order = order.join(",");
        const button = form.querySelector("[data-pick-submit]");
        button.disabled = order.length === 0;
        button.textContent = order.length ? t("Add {0}", order.length) : t("Add");
    });

    // Capture phase, before nav.js reads the form: the ticked boxes are sent as hidden fields in the order ticked.
    document.addEventListener("submit", (event) => {
        const form = event.target.closest("form[data-pick-multi]");
        if (!form) {
            return;
        }
        form.querySelectorAll("input[data-pick-order]").forEach((input) => input.remove());
        const boxes = form.querySelectorAll("input[name='exerciseIds']:not([data-pick-order])");
        boxes.forEach((box) => { box.disabled = true; });
        (form.dataset.order || "").split(",").filter(Boolean).forEach((id) => {
            const input = document.createElement("input");
            input.type = "hidden";
            input.name = "exerciseIds";
            input.value = id;
            input.dataset.pickOrder = "";
            form.appendChild(input);
        });
        // Usable again if the page stays (no connection).
        setTimeout(() => boxes.forEach((box) => { box.disabled = false; }), 0);
    }, true);

    // "Create a custom exercise" from a search with no match takes the search text as the name.
    document.addEventListener("click", (event) => {
        const link = event.target.closest("[data-create-exercise]");
        if (!link) {
            return;
        }
        const search = document.querySelector("input[data-filter]");
        const url = new URL(link.getAttribute("href"), location.href);
        url.searchParams.set("name", search ? search.value.trim() : "");
        link.setAttribute("href", url.pathname + url.search);
    }, true);

    // ---- reorder mode: drag a handle, or use the up and down buttons; the hidden ids are sent in screen order ----

    let dragging = null;
    document.addEventListener("pointerdown", (event) => {
        const handle = event.target.closest("[data-reorder] .drag-handle");
        if (!handle) {
            return;
        }
        event.preventDefault();
        const item = handle.closest("li");
        handle.setPointerCapture(event.pointerId);
        dragging = { item, list: item.parentElement, y: event.clientY };
        item.classList.add("is-dragging");
    });
    document.addEventListener("pointermove", (event) => {
        if (!dragging) {
            return;
        }
        const { item, list } = dragging;
        const follow = () => { item.style.transform = `translateY(${event.clientY - dragging.y}px)`; };
        follow();
        // Swap with a neighbour while the item's middle is past the neighbour's, keeping it under the finger.
        for (let moved = true; moved;) {
            moved = false;
            const mid = item.getBoundingClientRect().top + item.offsetHeight / 2;
            const prev = item.previousElementSibling;
            const next = item.nextElementSibling;
            if (prev && mid < prev.getBoundingClientRect().top + prev.offsetHeight / 2) {
                list.insertBefore(item, prev);
                dragging.y -= prev.offsetHeight;
                moved = true;
            } else if (next && mid > next.getBoundingClientRect().top + next.offsetHeight / 2) {
                list.insertBefore(next, item);
                dragging.y += next.offsetHeight;
                moved = true;
            }
            follow();
        }
    });
    for (const name of ["pointerup", "pointercancel"]) {
        document.addEventListener(name, () => {
            if (dragging) {
                dragging.item.style.transform = "";
                dragging.item.classList.remove("is-dragging");
                dragging = null;
            }
        });
    }
    document.addEventListener("click", (event) => {
        const button = event.target.closest("[data-reorder] [data-move]");
        if (!button) {
            return;
        }
        const item = button.closest("li");
        if (button.dataset.move === "-1" && item.previousElementSibling) {
            item.parentElement.insertBefore(item, item.previousElementSibling);
        } else if (button.dataset.move === "1" && item.nextElementSibling) {
            item.parentElement.insertBefore(item.nextElementSibling, item);
        }
        if (event.detail === 0) button.focus();
    });

    // ---- Change food on the confirmation list: search, then the picked food goes on that row ----

    let changeRow = null;
    document.addEventListener("click", (event) => {
        const open = event.target.closest("[data-change-food]");
        if (open) {
            changeRow = document.querySelector(`.result[data-row="${open.dataset.changeFood}"]`);
            const sheet = document.getElementById("change-food-sheet");
            const search = sheet.querySelector("[data-change-search]");
            search.value = open.dataset.query || "";
            sheet.querySelector("#change-food-results").replaceChildren();
            window.gymSheet.show(sheet, open, { keyboard: event.detail === 0 });
            if (search.value && window.htmx) {
                window.htmx.trigger(search, "search");
            }
            return;
        }
        const pick = event.target.closest("[data-candidate]");
        // On an entry's page the pick is saved at once: the entry takes that food at its amount.
        const entryForm = pick && !changeRow ? document.querySelector("form[data-entry-food]") : null;
        if (entryForm) {
            entryForm.elements.foodItemId.value = pick.dataset.candidate;
            entryForm.requestSubmit();
            return;
        }
        if (!pick || !changeRow) {
            return;
        }
        cardFoodPicked(changeRow, pick.dataset);
        setRowFood(changeRow, pick.dataset.candidate, pick.dataset);
        // Another food entirely: the cooked-or-dry question was about the old one.
        changeRow.querySelector("[data-state-choice]")?.remove();
        const notes = [];
        if (pick.dataset.estimated === "true") {
            notes.push(t("These values are estimated from the recipe, not read from a label."));
        }
        showChosenFood(changeRow, { name: pick.dataset.name, status: pick.dataset.status, kcal: pick.dataset.kcal, protein: pick.dataset.protein, notes, unit: pick.dataset.unit, source: pick.dataset.source });
        // The totals of the page the card is on follow.
        changeRow.querySelector('input[name$="Grams"]').dispatchEvent(new Event("input", { bubbles: true }));
        window.gymSheet.hide();
        changeRow = null;
    });

    // A template renamed in place: its titles follow (the large title, the compact one, the tab's).
    document.body.addEventListener("gym:renamed", (event) => {
        const name = event.detail.name;
        document.querySelectorAll(".large-title, .topbar-title").forEach((el) => { el.textContent = name; });
        document.title = name + " · Plate";
    });

    // The weekly rate and the goal weight only apply to a cut or bulk (SPEC 7, 10): for Maintain the rows are hidden
    // (app.css) and the fields disabled, so they are neither checked nor sent. Otherwise the rate, which is the first of
    // the two, is required, with a typical one as the hint.
    const syncRate = (form) => {
        const rate = form.querySelector("[data-rate-row] input");
        const goal = form.elements.goal && form.elements.goal.value;
        if (!rate || !goal) {
            return;
        }
        form.querySelectorAll("[data-rate-row] input").forEach((input) => { input.disabled = goal === "Maintain"; });
        rate.max = goal === "Bulk" ? "0.5" : "1";
        if (rate.disabled) rate.setCustomValidity("");
        else validateDecimal(rate);
        rate.required = !rate.disabled;
        rate.placeholder = rate.dataset["hint" + goal] || "";
    };
    // A goal weight belongs to its direction: on a turn from a cut to a bulk the field is emptied, and so is a weight kept
    // through Maintain that is behind or under 1 kg away (CutCheck.KeepsGoalWeight). Turning back brings the first one back.
    const syncGoalWeight = (form) => {
        const field = form.elements.goalWeightKg;
        const goal = form.elements.goal.value;
        if (!field || goal === "Maintain" || goal === field.dataset.goal) {
            return;
        }
        const before = field.dataset.goal;
        const kept = field.dataset["kept" + goal];
        const [now, target] = [decimal(field.dataset.weight), decimal(field.value)];
        const fits = (goal) => !(now > 0 && target > 0) || (goal === "Cut" ? now - target : target - now) >= 1;
        const other = goal === "Cut" ? "Bulk" : "Cut";
        if (before) field.dataset["kept" + before] = field.value;
        if (kept !== undefined) field.value = kept;
        else if (before) field.value = "";
        else if (!fits(goal)) {
            // Kept through Maintain for the other direction, so that one gets it back.
            if (fits(other)) field.dataset["kept" + other] = field.value;
            field.value = "";
        }
        field.dataset.goal = goal;
        validateDecimal(field);
    };
    const syncRates = () => document.querySelectorAll("form:has([data-rate-row])").forEach(syncRate);
    document.addEventListener("change", (event) => {
        if (event.target.name === "goal" && event.target.form) {
            const form = event.target.form;
            syncRate(form);
            syncGoalWeight(form);
            const rate = form.querySelector("[data-rate-row] input");
            if (form.id === "goal-form" && rate?.required && !rate.value) rate.focus();
        }
    });
    // The browser's own bubble on a plain form (setup) uses the app's words too.
    document.addEventListener("invalid", (event) => {
        const field = event.target;
        if (field.dataset && field.dataset.missing && field.validity.valueMissing) {
            field.setCustomValidity(field.dataset.missing);
        }
    }, true);
    document.addEventListener("input", (event) => {
        if (event.target.dataset && event.target.dataset.missing) {
            event.target.setCustomValidity("");
        }
    });
    document.addEventListener("gym:page", syncRates);
    document.body.addEventListener("htmx:afterSettle", syncRates); // the setup card redrawn from the chat

    // Forms that take a while (the food text parser): show the busy state and stop a second send.
    document.addEventListener("submit", (event) => {
        const form = event.target.closest("form[data-busy]");
        if (form && !event.defaultPrevented) {
            form.classList.add("is-busy");
            form.querySelectorAll("button[type=submit]").forEach((b) => { b.disabled = true; });
        }
    });
    window.addEventListener("pageshow", () => {
        document.querySelectorAll("form.is-busy").forEach((form) => {
            form.classList.remove("is-busy");
            form.querySelectorAll("button[type=submit]").forEach((b) => { b.disabled = false; });
        });
    });

    // The anti-forgery token for fetch requests: the layout puts it in <body hx-headers>, and nav.js keeps it
    // current across page swaps. Read it at send time, never store it.
    window.gymToken = () => {
        try {
            return JSON.parse(document.body.getAttribute("hx-headers") || "{}").RequestVerificationToken || "";
        } catch {
            return "";
        }
    };

    if ("serviceWorker" in navigator) {
        navigator.serviceWorker.register("/sw.js").catch((error) => window.gymReport?.("service-worker", error));
    }

    // A one-line text area (a food name that wraps to fit): Enter doesn't add a line break. One whose key says Done
    // also closes the keyboard, and leaving the field saves it.
    document.addEventListener("keydown", (event) => {
        if (event.key === "Enter" && event.target.matches && event.target.matches("textarea[data-one-line]")) {
            event.preventDefault();
            if (event.target.getAttribute("enterkeyhint") === "done" && !event.isComposing) event.target.blur();
        }
    });

    // Decimal text fields accept both keyboards' separators. The browser ignores min/max on text inputs.
    const decimalField = 'input[type="text"][inputmode="decimal"]:is([min], [max])';
    function validateDecimal(field) {
        const trimmed = field.value.trim();
        const value = Number(trimmed.replace(",", "."));
        const below = field.min && value < Number(field.min);
        const above = field.max && value > Number(field.max);
        field.setCustomValidity(!trimmed || !Number.isFinite(value) || field.readOnly || (!below && !above) ? ""
            : below ? t("Enter {0} or more.", field.min) : t("Enter {0} or less.", field.max));
    }

    syncRates();

    function syncIncluded(row) {
        const included = row.querySelector('input[name$=".Include"]').checked;
        for (const field of row.querySelectorAll("textarea, input:not([type=checkbox], [type=hidden])")) {
            // Readonly fields still post their values, but do not take part in native constraint validation.
            field.readOnly = !included || (field.closest(".per100") && !!row.closest('[data-module="recipe-editor"]')
                && !!row.querySelector('[name$=".FoodItemId"]').value);
            if (field.matches(decimalField)) validateDecimal(field);
        }
    }

    document.addEventListener("input", event => {
        if (event.target.matches(decimalField)) validateDecimal(event.target);
    });
    document.addEventListener("change", event => {
        if (event.target.matches('.result input[name$=".Include"]')) syncIncluded(event.target.closest(".result"));
    });
    document.addEventListener("htmx:afterSwap", event => {
        event.detail.target.querySelectorAll?.(".result").forEach(syncIncluded);
    });

    // Live totals beside the amount on portion forms.
    document.addEventListener("input", (event) => {
        const row = event.target.closest("[data-per100]");
        if (!row) {
            return;
        }
        const grams = decimal(row.querySelector('input[name$="Grams"], input[name="grams"]')?.value) || 0;
        const per = row.dataset.per100.split(",").map(Number);
        const out = row.querySelector("[data-totals]");
        if (out) {
            const f = grams / 100;
            out.textContent = t("{0} kcal · {1} g protein", Math.round(per[0] * f), (per[1] * f).toFixed(1));
        }
        // A saved meal's total follows its items.
        const meal = row.closest("[data-meal-totals]");
        const total = meal && meal.querySelector("[data-meal-total]");
        if (total) {
            let kcal = 0, protein = 0;
            meal.querySelectorAll("[data-per100]").forEach(item => {
                const g = decimal(item.querySelector('input[name="grams"]').value) || 0;
                const [k, p] = item.dataset.per100.split(",").map(Number);
                kcal += k * g / 100;
                protein += p * g / 100;
            });
            meal.querySelectorAll("[data-fixed-kcal]").forEach(item => {
                kcal += Number(item.dataset.fixedKcal) || 0;
                protein += Number(item.dataset.fixedProtein) || 0;
            });
            total.textContent = t("{0} kcal · {1} g protein", Math.round(kcal), protein.toFixed(1));
        }
    });

    // An entry's numbers follow its amount before Save: they scale with it, as Save does (QA 2026-11-24 L6).
    document.addEventListener("input", (event) => {
        const stats = event.target.matches('input[name="grams"]') && document.querySelector("[data-entry-stats]");
        if (!stats || !event.target.closest('form[action^="/food/entries/"]')) {
            return;
        }
        const grams = decimal(event.target.value);
        const was = Number(stats.dataset.grams);
        const f = grams > 0 && was > 0 ? grams / was : 1;
        stats.querySelectorAll("[data-stat]").forEach(stat => {
            stat.textContent = String(Math.round(Number(stat.dataset.stat) * f));
        });
    });

    function formatCount(units, of) {
        const n = String(units);
        if (of === "pack") return units === 1 ? t("1 pack") : t("{0} packs", n);
        if (of === "serving") return units === 1 ? t("1 srv") : t("{0} srvs", n);
        return units === 1 ? t("1 pc") : t("{0} pcs", n);
    }

    // Puts a food's id, values, name and state into a confirmation row's fields.
    function setRowFood(row, id, d) {
        const i = row.dataset.row;
        const set = (field, value) => {
            const input = row.querySelector(`[name="items[${i}].${field}"]`);
            if (input) {
                input.value = value || "";
            }
        };
        set("FoodItemId", id);
        set("Kcal", d.kcal);
        set("Protein", d.protein);
        set("Carbs", d.carbs);
        set("Fat", d.fat);
        set("Fiber", d.fiber);
        set("SaturatedFat", d.satfat);
        set("MatchModel", "");
        // The row is named after the food it now is, with that food's raw or cooked state.
        set("Description", d.name);
        set("Status", d.status);
        // Its amount is in that food's unit (app.css shows g or ml).
        const recipe = !!row.closest('[data-module="recipe-editor"]');
        row.classList.toggle("in-millilitres", !recipe && d.unit === "ml");
        if (recipe) row.querySelectorAll(".per100 input").forEach(input => { input.readOnly = !!id; });
    }

    // "When did you weigh it?": the same staple cooked or dry; the grams stay, the food and its values change.
    document.addEventListener("click", (event) => {
        const button = event.target.closest("[data-state-choice] [data-choice-food]");
        if (!button || button.getAttribute("aria-pressed") === "true") {
            return;
        }
        const row = button.closest(".result");
        const d = button.dataset;
        setRowFood(row, d.choiceFood, d);
        showChosenFood(row, {
            name: d.name, status: d.status, kcal: d.kcal, protein: d.protein, state: d.state, source: row.dataset.source,
            notes: [t(d.state === "cooked" ? "Counted as weighed after cooking." : "Counted as weighed before cooking.")],
        });
        row.querySelector('input[name$="Grams"]').dispatchEvent(new Event("input", { bubbles: true }));
    });

    function showChosenFood(row, match) {
        row.dataset.chosenFood = JSON.stringify(match);
        // A restored review shows the cooked-or-dry answer it was left on; another food picked has no such question.
        if (!match.state) {
            row.querySelector("[data-state-choice]")?.remove();
        }
        row.querySelectorAll("[data-state-choice] [data-choice-food]").forEach((b) => {
            const on = b.dataset.state === match.state;
            b.setAttribute("aria-pressed", String(on));
            b.classList.toggle("is-active", on);
        });
        const status = row.querySelector("[data-status]");
        status.textContent = match.status || "";
        status.hidden = !match.status;
        row.dataset.per100 = `${match.kcal},${match.protein}`;
        const using = row.querySelector("[data-using]");
        using.textContent = t("Database: {0}", match.name);
        using.hidden = false;
        row.querySelectorAll("[data-note], [data-estimating]").forEach((note) => note.remove());
        // Notes about the new food (its counted amount, estimated values), kept with it so a restored review shows them too.
        const anchor = row.querySelector("[data-notes-anchor]");
        for (const text of match.notes || []) {
            const span = document.createElement("span");
            span.dataset.note = "";
            span.textContent = text;
            anchor.before(span);
        }
        // A card names where the food is from; "Your usual" or "Check match" were about the old food.
        row.querySelector("[data-chip]").hidden = true;
        if (match.source) row.dataset.source = match.source;
        // A drink stays in ml on any food, 1 ml taken as 1 g; otherwise the food's own unit. A recipe counts in g (5.12).
        if (match.unit && !row.closest('[data-module="recipe-editor"]')) {
            const ml = match.unit === "ml" || row.dataset.liquid === "true";
            row.classList.toggle("in-millilitres", ml);
            row.querySelector("[data-unit-field]").value = ml ? "Millilitres" : "Grams";
        }
        renderCard(row);
    }

    // ---- Food cards on Check foods and in the recipe editor (SPEC 7). The grams field is the amount; the count is read from it and the weight of one
    // piece, pack or serving (ReviewQuantity in Plate.Core, which this mirrors), so the two never disagree. ----

    const tenth = (x) => Math.round(x * 10) / 10;
    const EPS = 1e-9;

    function nextStep(value, step, dir) {
        return dir > 0 ? (Math.floor(value / step + EPS) + 1) * step : (Math.ceil(value / step - EPS) - 1) * step;
    }

    // One tap of + or −: the next half piece, or the next 10 g, in that direction; never below one step, never past 3000 g.
    function stepAmount(grams, unitGrams, inUnits, dir) {
        if (inUnits && unitGrams > 0) {
            const units = nextStep(grams / unitGrams, 0.5, dir);
            if (units < 0.5 - EPS) return grams < 0.5 * unitGrams ? grams : tenth(0.5 * unitGrams);
            const next = tenth(units * unitGrams);
            return next > 3000 ? grams : next;
        }
        const g = nextStep(grams, 10, dir);
        if (g < 10 - EPS) return grams < 10 ? grams : 10;
        return Math.min(3000, tenth(g));
    }

    const macro = (x) => (x < 10 ? tenth(x) : Math.round(x));
    const cardMillilitres = (row) => row.classList.contains("in-millilitres");
    const cardAmount = (row, grams) => t(cardMillilitres(row) ? "{0} ml" : "{0} g", String(tenth(grams)));
    const cardCount = (row, units) => formatCount(units, row.dataset.amountOf || "piece");
    const cardGramsInput = (row) => row.querySelector('input[name$=".Grams"]');
    const SOURCES = { ai: "AI estimate", usda: "USDA", mine: "Your food", off: "Open Food Facts", db: "Database" };

    function renderCard(row) {
        const input = cardGramsInput(row);
        const grams = decimal(input.value);
        const valid = Number.isFinite(grams) && grams > 0;
        const unitGrams = decimal(row.dataset.unitGrams) || 0;
        if (!(unitGrams > 0)) row.dataset.mode = "grams";
        const inUnits = row.dataset.mode === "units";
        const units = unitGrams > 0 && valid ? tenth(grams / unitGrams) : null;

        const count = row.querySelector("[data-qty-count]");
        count.hidden = !inUnits;
        count.textContent = inUnits && units !== null ? cardCount(row, units) : "";
        row.querySelector("[data-qty-grams]").hidden = inUnits;
        input.style.width = `${Math.max(1, input.value.length) + 0.5}ch`;
        row.querySelector("[data-qty-sub]").textContent = !valid ? ""
            : inUnits ? cardAmount(row, grams) : units !== null ? t("≈ {0}", cardCount(row, units)) : "";
        row.querySelector("[data-qty-units]").hidden = !(unitGrams > 0);
        row.querySelector("[data-unit-word]").textContent = t({ pack: "packs", serving: "srvs" }[row.dataset.amountOf] || "pcs");
        row.querySelectorAll("[data-qty-mode]").forEach((b) => b.setAttribute("aria-pressed", String((b.dataset.qtyMode === "units") === inUnits)));
        row.querySelectorAll("[data-qty-step]").forEach((b) => {
            b.disabled = !valid || stepAmount(grams, unitGrams, inUnits, Number(b.dataset.qtyStep)) === grams;
        });

        const per = ["Kcal", "Protein", "Carbs", "Fat"].map((name) => decimal(row.querySelector(`[name$=".${name}"]`).value) || 0);
        const f = valid ? grams / 100 : 0;
        const set = (name, text) => { row.querySelector(`[data-macro="${name}"]`).textContent = text; };
        set("kcal", String(Math.round(per[0] * f)));
        set("protein", t("{0} g", String(macro(per[1] * f))));
        set("carbs", t("{0} g", String(macro(per[2] * f))));
        set("fat", t("{0} g", String(macro(per[3] * f))));

        const note = row.querySelector("[data-piece-note]");
        note.hidden = !(unitGrams > 0);
        note.textContent = unitGrams > 0 ? t(row.dataset.source === "mine" ? "{0} = {1}" : "{0} ≈ {1}", cardCount(row, 1), cardAmount(row, unitGrams)) : "";
        row.querySelector("[data-source-label]").textContent = t(SOURCES[row.dataset.source] || SOURCES.db);
        row.querySelector("[data-ai-values]").hidden = row.dataset.source !== "ai";
    }

    const foodCount = (n) => (n === 0 ? t("Nothing selected") : n === 1 ? t("1 food") : t("{0} foods", String(n)));
    const ingredientCount = (n) => (n === 1 ? t("1 ingredient") : t("{0} ingredients", String(n)));

    // The bar under the list: how many foods will be saved and their calories; Save waits for at least one.
    function renderReviewTotals(form, countText) {
        let foods = 0;
        let kcal = 0;
        form.querySelectorAll("[data-card]").forEach((row) => {
            if (!row.querySelector('input[name$=".Include"]').checked) return;
            foods += 1;
            const grams = decimal(cardGramsInput(row).value);
            kcal += (decimal(row.querySelector('[name$=".Kcal"]').value) || 0) * (grams > 0 ? grams : 0) / 100;
        });
        form.querySelector("[data-review-count]").textContent = countText(foods);
        form.querySelector("[data-review-kcal]").textContent = t("{0} kcal", String(Math.round(kcal)));
        form.querySelector("[data-review-save]").disabled = foods === 0;
    }

    // Another food on a card: a counted amount keeps its count on the new food's weight; grams stay grams.
    function cardFoodPicked(row, d) {
        const input = cardGramsInput(row);
        const oldWeight = decimal(row.dataset.unitGrams) || 0;
        const weight = decimal(d[row.dataset.amountOf || "piece"]) || 0;
        const grams = decimal(input.value);
        if (row.dataset.mode === "units" && oldWeight > 0 && weight > 0 && grams > 0) {
            input.value = String(Math.min(3000, tenth(tenth(grams / oldWeight) * weight)));
        }
        row.dataset.unitGrams = weight > 0 ? String(weight) : "";
    }

    document.addEventListener("click", (event) => {
        const step = event.target.closest("[data-card] [data-qty-step]");
        const mode = !step && event.target.closest("[data-card] [data-qty-mode]");
        const toggle = !step && !mode && event.target.closest("[data-card] [data-per100-toggle]");
        if (toggle) {
            const panel = document.getElementById(toggle.getAttribute("aria-controls"));
            const open = toggle.getAttribute("aria-expanded") !== "true";
            toggle.setAttribute("aria-expanded", String(open));
            panel.hidden = !open;
            return;
        }
        if (!step && !mode) return;
        const row = (step || mode).closest("[data-card]");
        const input = cardGramsInput(row);
        if (input.readOnly) return;
        if (mode) {
            row.dataset.mode = mode.dataset.qtyMode;
            renderCard(row);
            input.form?.dispatchEvent(new Event("change")); // kept with the review's draft
            return;
        }
        if (step.disabled) return;
        const grams = decimal(input.value);
        if (!(grams > 0)) return;
        const next = stepAmount(grams, decimal(row.dataset.unitGrams) || 0, row.dataset.mode === "units", Number(step.dataset.qtyStep));
        input.value = String(next);
        input.dispatchEvent(new Event("input", { bubbles: true }));
    });

    // Keep edits to the last few reviews in this tab. Only the signed-in owner can load the
    // corresponding form, and each review has its own server-generated request id.
    function reviewStorageKey() {
        return "plate.food-reviews." + document.documentElement.dataset.userId;
    }

    // ---- Foods picked on the Search tab (SPEC 7), saved together ----
    // They are kept in this browser tab per account, one set per day and meal ({ "2026-12-22|Lunch": { id, items } }), so
    // they last through new searches and a product's own page. A set's id is the requestId it is saved with: sent twice,
    // it is logged once, and the Food day drops the set it says was saved.
    let picksUnstored = null; // when the browser refuses storage, the picks last as long as the page's scripts
    const picksKey = () => "plate.food-picks." + document.documentElement.dataset.userId;

    function readPicks() {
        if (picksUnstored) return picksUnstored;
        try { return JSON.parse(sessionStorage.getItem(picksKey())) || {}; } catch { return {}; }
    }

    function writePicks(all) {
        const kept = Object.fromEntries(Object.entries(all).filter(([, set]) => set.items.length > 0).slice(-8));
        try {
            sessionStorage.setItem(picksKey(), JSON.stringify(kept));
            picksUnstored = null;
        } catch {
            picksUnstored = kept;
        }
    }

    // A result row's or a product page's form as a pick; a food already picked takes the new amount.
    function pickFood(form, when, id) {
        const all = readPicks();
        const set = all[when] ||= { id, items: [] };
        const food = form.elements.foodItemId.value;
        const grams = form.elements.grams.value;
        const known = set.items.find((item) => item.food === food);
        if (known) {
            known.grams = grams;
        } else {
            set.items.push({ food, grams, source: form.elements.source.value, given: form.elements.name?.value || "",
                name: form.elements.name?.value || form.dataset.name, unit: form.dataset.unit, per100: form.dataset.per100 });
        }
        delete set.told;
        writePicks(all);
    }

    // On the Food day: the saved set goes, and one left unsaved is mentioned once.
    function settlePicks(savedId) {
        const all = readPicks();
        const left = Object.entries(all).filter(([, set]) => set.id !== savedId);
        const waiting = left.filter(([, set]) => !set.told);
        if (left.length === Object.keys(all).length && waiting.length === 0) return;
        waiting.forEach(([, set]) => { set.told = true; });
        writePicks(Object.fromEntries(left));
        if (waiting.length > 0) window.gymToast(t("The foods you selected in Search aren't saved yet."));
    }

    // Your foods, after one was deleted: it can't be saved any more, so it leaves the picks of every day and meal.
    window.gymModule("food-deleted", (root) => {
        const all = readPicks();
        if (!Object.values(all).some((set) => set.items.some((item) => item.food === root.dataset.food))) return;
        Object.values(all).forEach((set) => { set.items = set.items.filter((item) => item.food !== root.dataset.food); });
        writePicks(all);
    });

    window.gymModule("food-picks", (root) => {
        const when = `${root.dataset.date}|${root.dataset.meal}`;
        const section = root.querySelector("[data-picks]");
        const list = root.querySelector("[data-picks-list]");
        const template = root.querySelector("[data-pick-row]");
        const bar = root.querySelector("[data-picks-bar]");
        const freshId = bar.elements.requestId.value;
        const resultForms = () => Array.from(root.querySelectorAll('form[action="/food/log-item"]'));
        const picks = () => readPicks()[when]?.items || [];
        const follow = (input) => input.dispatchEvent(new Event("input", { bubbles: true })); // its kcal and limits

        function change(edit) {
            const all = readPicks();
            if (!all[when]) return;
            edit(all[when]);
            writePicks(all);
        }

        function renderBar() {
            const items = picks();
            const kcal = items.reduce((sum, item) => sum + (Number(item.per100.split(",")[0]) || 0) * Math.max(0, decimal(item.grams) || 0) / 100, 0);
            bar.querySelector("[data-review-count]").textContent = foodCount(items.length);
            bar.querySelector("[data-review-kcal]").textContent = t("{0} kcal", String(Math.round(kcal)));
        }

        function renderResults() {
            const items = picks();
            resultForms().forEach((form) => {
                const item = items.find((i) => i.food === form.elements.foodItemId.value);
                form.querySelector("[data-pick-toggle]").setAttribute("aria-pressed", String(!!item));
                if (item && form.elements.grams.value !== item.grams) {
                    form.elements.grams.value = item.grams;
                    follow(form.elements.grams);
                }
            });
        }

        function render() {
            const items = picks();
            bar.elements.requestId.value = readPicks()[when]?.id || freshId;
            list.replaceChildren(...items.map((item, n) => {
                const row = template.content.firstElementChild.cloneNode(true);
                row.dataset.pick = item.food;
                row.dataset.per100 = item.per100;
                const values = { FoodItemId: item.food, Source: item.source, Name: item.given, Title: item.name, Grams: item.grams };
                row.querySelectorAll("[data-field]").forEach((field) => {
                    field.name = `items[${n}].${field.dataset.field}`;
                    field.value = values[field.dataset.field];
                });
                row.querySelector("[data-pick-name]").textContent = item.name;
                row.querySelector("[data-pick-unit]").textContent = item.unit;
                row.querySelector("[data-unpick]").setAttribute("aria-label", t("Remove {0}", item.name));
                return row;
            }));
            section.hidden = bar.hidden = items.length === 0;
            list.querySelectorAll('[data-field="Grams"]').forEach(follow);
            renderResults();
            renderBar();
        }

        // The list above the results grows and shrinks; what was tapped stays under the finger.
        function renderAround(element) {
            const before = element.getBoundingClientRect().top;
            render();
            if (element.isConnected) window.scrollBy({ top: element.getBoundingClientRect().top - before, behavior: "instant" });
        }

        const unpick = (food) => change((set) => { set.items = set.items.filter((item) => item.food !== food); });

        root.addEventListener("submit", (event) => {
            if (!event.target.matches('form[action="/food/log-item"]')) return;
            event.preventDefault();
            pickFood(event.target, when, freshId);
            renderAround(event.target);
        });
        root.addEventListener("click", (event) => {
            const toggle = event.target.closest('[data-pick-toggle][aria-pressed="true"]');
            const remove = event.target.closest("[data-unpick]");
            if (toggle) {
                event.preventDefault();
                // Enter in the amount presses the button too; the amount already follows, so the food stays.
                if (event.detail === 0 && document.activeElement === toggle.form.elements.grams) return;
                unpick(toggle.form.elements.foodItemId.value);
                renderAround(toggle);
            } else if (remove) {
                unpick(remove.closest("[data-pick]").dataset.pick);
                render();
                if (event.detail === 0) (list.querySelector("[data-unpick]") || root.querySelector('input[name="q"]')).focus();
            }
        });
        // An amount changed in the list or on the result is the same amount.
        root.addEventListener("input", (event) => {
            const row = event.target.closest("[data-pick]");
            const form = !row && event.target.name === "grams" ? event.target.form : null;
            if (!row && !form) return;
            const food = row ? row.dataset.pick : form.elements.foodItemId.value;
            const item = picks().find((i) => i.food === food);
            if (!item || item.grams === event.target.value) return;
            change((set) => { set.items.find((i) => i.food === food).grams = event.target.value; });
            if (row) {
                renderResults();
            } else {
                const field = list.querySelector(`[data-pick="${food}"] [data-field="Grams"]`);
                field.value = event.target.value;
                follow(field);
            }
            renderBar();
        });
        const onLoad = () => renderResults(); // new results as the search is typed
        document.addEventListener("htmx:load", onLoad);
        render();
        return () => document.removeEventListener("htmx:load", onLoad);
    });

    window.gymModule("food-pick-product", (form) => {
        form.addEventListener("submit", (event) => {
            event.preventDefault();
            pickFood(form, `${form.elements.date.value}|${form.elements.meal.value}`, form.elements.requestId.value);
            window.gymNav(form.dataset.back, { push: false, restoreScroll: true });
        });
    });

    window.gymModule("food-review-saved", root => {
        const id = root.dataset.savedReview;
        settlePicks(id);
        if (!id) return;
        try {
            const key = reviewStorageKey();
            const drafts = JSON.parse(sessionStorage.getItem(key));
            if (!drafts || !(id in drafts)) return;
            delete drafts[id];
            if (Object.keys(drafts).length) sessionStorage.setItem(key, JSON.stringify(drafts));
            else sessionStorage.removeItem(key);
        } catch {}
    });

    // The recipe editor (SPEC 7 Food): its ingredients are Check foods cards, so amounts, Change food and the
    // cooked-or-dry choice work as there. Here: the bar, the dish's values per 100 g as the cards and the cooked weight
    // change, the typed ingredients cleared once they are cards, and Enter in the food search searching rather than
    // saving the recipe.
    window.gymModule("recipe-editor", (form) => {
        const rows = form.querySelector("#recipe-rows");
        const values = form.querySelector("[data-recipe-values]");
        const empty = form.querySelector("[data-recipe-empty]");
        function update() {
            const total = { grams: 0, Kcal: 0, Protein: 0, Carbs: 0, Fat: 0 };
            const cards = rows.querySelectorAll("[data-card]");
            cards.forEach((row) => {
                renderCard(row);
                const g = decimal(cardGramsInput(row).value);
                if (!(g > 0) || !row.querySelector('input[name$=".Include"]').checked) return;
                total.grams += g;
                for (const name of ["Kcal", "Protein", "Carbs", "Fat"]) {
                    total[name] += (decimal(row.querySelector(`[name$=".${name}"]`).value) || 0) * g / 100;
                }
            });
            empty.hidden = cards.length > 0;
            renderReviewTotals(form, ingredientCount);
            // Rounded as saving rounds them (RecipeMath): kcal whole, the rest to 0.1.
            const cooked = decimal(form.elements.yieldGrams.value);
            const weight = cooked > 0 ? cooked : total.grams;
            values.hidden = !(total.grams > 0);
            const set = (name, text) => {
                const el = values.querySelector(`[data-dish="${name}"]`);
                if (el.textContent !== text) el.textContent = text;
            };
            const per100 = (x) => (weight > 0 ? x * 100 / weight : 0);
            set("kcal", String(Math.round(per100(total.Kcal))));
            set("protein", t("{0} g", String(tenth(per100(total.Protein)))));
            set("carbs", t("{0} g", String(tenth(per100(total.Carbs)))));
            set("fat", t("{0} g", String(tenth(per100(total.Fat)))));
        }
        const onInput = () => update();
        rows.querySelectorAll(".result").forEach(syncIncluded);
        const onSwap = (event) => {
            if (event.detail.target === rows) {
                const elt = event.detail.requestConfig?.elt;
                if (elt?.matches("[data-recipe-parse]")) form.elements.text.value = "";
                // A food picked from the search is now a row: the search is done.
                if (elt?.matches("[data-recipe-add]")) {
                    form.elements.q.value = "";
                    form.querySelector("#recipe-search-results").replaceChildren();
                }
                update();
            }
        };
        const onKey = (event) => {
            if (event.key === "Enter" && event.target.matches('input[name="q"]')) {
                event.preventDefault();
                window.htmx?.trigger(event.target, "search");
            }
        };
        form.addEventListener("input", onInput);
        form.addEventListener("change", onInput);
        form.addEventListener("keydown", onKey);
        // Another food from the Change food sheet (outside the form) or the other state changes a row's values without
        // an input event.
        const onClick = () => setTimeout(update);
        document.addEventListener("click", onClick);
        document.addEventListener("htmx:afterSwap", onSwap);
        update();
        return () => {
            document.removeEventListener("click", onClick);
            document.removeEventListener("htmx:afterSwap", onSwap);
        };
    });

    // Native Back can restore an old document without asking the server whether this review, or these picks, were saved.
    window.addEventListener("pageshow", event => {
        if (event.persisted && document.querySelector('[data-module="food-review"], [data-module="food-picks"]')) location.reload();
    });

    window.gymModule("food-review", (root) => {
        const form = root.querySelector("form");
        const id = form.elements.requestId.value;
        const key = reviewStorageKey();
        const rows = Array.from(form.querySelectorAll("[data-row]"));
        const fields = row => Array.from(row.querySelectorAll("[name]"));
        function readDrafts() {
            try { return JSON.parse(sessionStorage.getItem(key)) || {}; } catch { return {}; }
        }
        const saved = readDrafts()[id];
        if (Array.isArray(saved) && saved.length === rows.length) {
            rows.forEach((row, index) => {
                const draft = saved[index];
                for (const field of fields(row)) {
                    if (!(field.name in draft.fields)) continue;
                    if (field.type === "checkbox") field.checked = draft.fields[field.name];
                    else field.value = draft.fields[field.name];
                }
                if (draft.editedNutrition) row.dataset.userEditedNutrition = "1";
                if (draft.match) showChosenFood(row, draft.match);
                if ("unitGrams" in draft) row.dataset.unitGrams = draft.unitGrams || "";
                if (draft.mode) row.dataset.mode = draft.mode;
                syncIncluded(row);
                row.querySelector('[name$=".Grams"]').dispatchEvent(new Event("input", { bubbles: true }));
            });
        }
        function save() {
            const drafts = readDrafts();
            delete drafts[id];
            drafts[id] = rows.map(row => ({
                fields: Object.fromEntries(fields(row).map(f => [f.name, f.type === "checkbox" ? f.checked : f.value])),
                match: row.dataset.chosenFood ? JSON.parse(row.dataset.chosenFood) : null,
                editedNutrition: row.dataset.userEditedNutrition === "1",
                unitGrams: row.dataset.unitGrams || null,
                mode: row.dataset.mode || null,
            }));
            try { sessionStorage.setItem(key, JSON.stringify(Object.fromEntries(Object.entries(drafts).slice(-8)))); } catch {}
        }
        const render = () => {
            rows.forEach(renderCard);
            renderReviewTotals(form, foodCount);
        };
        render();
        const onInput = (event) => {
            render();
            if (event.target.closest?.(".per100")) {
                const row = event.target.closest("[data-row]");
                if (row) {
                    row.dataset.userEditedNutrition = "1";
                    row.querySelector("[data-estimating]")?.remove();
                }
            }
            save();
        };
        const onChange = () => { render(); save(); };
        form.addEventListener("input", onInput);
        form.addEventListener("change", onChange);

        // Background food estimator (SPEC 6.1 step 6): refines unmatched rows without blocking Check foods or clobbering user edits.
        const estimateUrl = root.dataset.estimateUrl;
        const controller = estimateUrl ? new AbortController() : null;
        if (controller) {
            const replaceNotes = (row, notes) => {
                const container = row.querySelector(".result-notes");
                const amountNotes = new Set(Array.from(row.querySelectorAll("[data-amount-note]")).map(n => n.textContent));
                container.querySelectorAll("[data-note]:not([data-amount-note])").forEach(n => n.remove());
                const anchor = container.querySelector("[data-notes-anchor]");
                for (const text of notes || []) {
                    // On a card the source note already says the numbers are the AI's.
                    if (amountNotes.has(text) || text === root.dataset.aiNote) continue;
                    const span = document.createElement("span");
                    span.dataset.note = "";
                    span.textContent = text;
                    anchor.before(span);
                }
            };
            const applyRoughFallback = () => {
                const fallback = t("The detailed estimate didn't come back, so these are rough numbers. Check them.");
                rows.forEach(row => {
                    const badge = row.querySelector("[data-estimating]");
                    if (!badge) return;
                    badge.remove();
                    if (row.dataset.userEditedNutrition === "1" || row.querySelector('[name$=".FoodItemId"]')?.value) return;
                    const existing = Array.from(row.querySelectorAll("[data-note]")).map(n => n.textContent);
                    if (!existing.includes(fallback)) replaceNotes(row, [...existing, fallback]);
                });
            };
            fetch(estimateUrl, {
                headers: { "Accept": "application/json", "X-Requested-With": "XMLHttpRequest" },
                signal: controller.signal,
            }).then(res => {
                if (!res.ok) throw new Error(String(res.status));
                return res.json();
            }).then(data => {
                root.querySelectorAll("[data-estimating]").forEach(el => el.remove());
                for (const u of data.rows || []) {
                    const row = rows[u.index];
                    if (!row || row.dataset.userEditedNutrition === "1" || row.querySelector('[name$=".FoodItemId"]')?.value) continue;
                    const i = row.dataset.row;
                    const set = (field, value) => {
                        const input = row.querySelector(`[name="items[${i}].${field}"]`);
                        if (input) input.value = value ?? "";
                    };
                    set("Kcal", u.kcal);
                    set("Protein", u.protein);
                    set("Carbs", u.carbs);
                    set("Fat", u.fat);
                    set("Fiber", u.fiber);
                    set("SaturatedFat", u.saturatedFat);
                    row.dataset.per100 = `${u.kcal},${u.protein}`;
                    replaceNotes(row, u.notes);
                    row.querySelector('[name$=".Grams"]')?.dispatchEvent(new Event("input", { bubbles: true }));
                }
            }).catch(() => {
                if (!controller.signal.aborted) applyRoughFallback();
            });
        }

        return () => {
            controller?.abort();
            form.removeEventListener("input", onInput);
            form.removeEventListener("change", onChange);
        };
    });

    window.gymModule("food-selection", root => {
        const toggle = document.querySelector("[data-select-entries]"); // in the top bar
        if (!toggle) return;
        const bar = root.querySelector("[data-selection-bar]");
        const rows = [...root.querySelectorAll("[data-entry]")];
        const selected = () => rows.filter(row => row.querySelector(".entry-check input").checked);
        const ids = (form, entries) => {
            form.querySelector("[data-ids]").replaceChildren(...entries.map(row => {
                const input = document.createElement("input");
                input.type = "hidden";
                input.name = "ids";
                input.value = row.dataset.entry;
                return input;
            }));
        };
        function refresh() {
            const entries = selected();
            bar.querySelector("[data-selection-count]").textContent = entries.length;
            bar.querySelector("[data-selection-kcal]").textContent = Math.round(entries.reduce((sum, row) => sum + Number(row.dataset.kcal), 0));
            bar.querySelectorAll("button").forEach(button => { button.disabled = !entries.length; });
            ids(bar, entries);
        }
        function selecting(on) {
            window.gymCloseSwipes?.();
            root.classList.toggle("selecting", on);
            toggle.setAttribute("aria-label", on ? toggle.dataset.done : toggle.dataset.select);
            toggle.querySelector(".icon").toggleAttribute("hidden", on);
            toggle.querySelector("span").hidden = !on;
            bar.hidden = !on;
            for (const row of rows) {
                row.querySelector(".entry-check").hidden = !on;
                row.querySelector(".entry-check input").checked = false;
                row.querySelector(".fd-entry").inert = on;
            }
            refresh();
        }
        toggle.disabled = false;
        // A reload or a trip back to this history entry restores selection mode with no rows checked.
        if (history.state?.foodSelection) selecting(true);
        toggle.addEventListener("click", () => {
            if (bar.hidden) {
                selecting(true);
                if (window.gymNav) history.pushState({ ...history.state, foodSelection: true }, "");
            } else if (history.state?.foodSelection) history.back();
            else selecting(false);
        });
        root.addEventListener("selection:close", () => selecting(false));
        root.addEventListener("change", event => {
            if (event.target.matches(".entry-check input")) refresh();
        });

        // Move, by swiping one row or for the selection, and Copy: one sheet and one request.
        const sheet = document.getElementById("move-sheet");
        const form = sheet.querySelector("[data-move-form]");
        const { date, operation } = form.elements;
        let moving = [];
        function showDay(day) {
            date.value = day || root.dataset.day; // a cleared date field goes back to the page's day
            const choices = [...form.querySelectorAll("[data-day-choice]")];
            choices.forEach(choice => {
                choice.classList.toggle("is-active", choice.value === date.value);
                choice.setAttribute("aria-pressed", String(choice.value === date.value));
            });
            date.parentElement.classList.toggle("is-active", choices.every(choice => choice.value !== date.value));
            // The meal they are all in already isn't somewhere to move them.
            const meals = new Set(moving.map(row => row.dataset.meal));
            const here = operation.value === "move" && date.value === root.dataset.day && meals.size === 1 ? [...meals][0] : null;
            form.querySelectorAll("[data-move-option]").forEach(option => { option.hidden = option.value === here; });
        }
        function choosePlace(entries, action, opener, keyboard) {
            moving = entries;
            operation.value = action.dataset.batch || "move";
            sheet.querySelector("#move-sheet-title").textContent = bar.querySelector(`[data-batch="${operation.value}"]`).dataset.title;
            sheet.querySelector("[data-move-names]").textContent = entries.map(row => row.dataset.name).join(", ");
            ids(form, entries);
            // Selecting added a Back step of its own, which a move to another day takes the place of.
            form.toggleAttribute("data-replace", !bar.hidden);
            showDay(root.dataset.day);
            window.gymSheet.show(sheet, opener, { keyboard });
        }
        form.querySelectorAll("[data-day-choice]").forEach(choice => choice.addEventListener("click", () => showDay(choice.value)));
        date.addEventListener("change", () => showDay(date.value));
        bar.querySelectorAll("[data-batch]").forEach(button => {
            button.addEventListener("click", event => choosePlace(selected(), button, button, event.detail === 0));
        });
        root.addEventListener("click", event => {
            const button = event.target.closest("[data-move-entry]");
            if (!button) return;
            const row = button.closest("[data-entry]");
            window.gymCloseSwipes?.();
            choosePlace([row], button, row.querySelector(".swipe-content"), event.detail === 0);
        });
    });

    // A report or an error of the admin area (English only) as the CLI prints it, to paste somewhere.
    window.gymModule("copy-text", (root) => {
        root.querySelector("[data-copy]").addEventListener("click", () => {
            navigator.clipboard.writeText(root.querySelector("[data-text]").textContent).then(
                () => window.gymToast("Copied."),
                () => window.gymToast("Couldn't copy."));
        });
    });

    // A new invite link in the admin area (English only): copy it, or hand it to the phone's share sheet.
    window.gymModule("invite-link", (root) => {
        const link = root.dataset.link;
        const copy = root.querySelector("[data-copy]");
        const share = root.querySelector("[data-share]");
        copy.addEventListener("click", () => {
            navigator.clipboard.writeText(link).then(
                () => window.gymToast("Link copied."),
                () => window.gymToast("Couldn't copy; select the link instead."));
        });
        if (navigator.share) {
            share.hidden = false;
            share.addEventListener("click", () => navigator.share({ title: "Plate", url: link }).catch(() => {}));
        }
    });
})();
