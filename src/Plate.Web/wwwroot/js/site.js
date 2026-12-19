// Shows htmx failures as a toast instead of failing silently, registers the service worker,
// and keeps the live per-portion totals on the food forms up to date.
(function () {
    "use strict";

    // Optional content loaded in the background (the weekly summary) just disappears when it can't load.
    const quiet = (event) => {
        const el = event.target.closest && event.target.closest("[data-quiet-on-error]");
        if (el) {
            el.remove();
            return true;
        }
        return false;
    };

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
        window.gymToast(xhr.status === 400 && xhr.responseText ? xhr.responseText : t("Something went wrong ({0}). Try again.", xhr.status));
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
    // field that changed (or the one that is missing), not at the bottom of the page.
    const showNear = (form, field) => {
        const card = field && field.closest(".list");
        if (form.hasAttribute("data-status-near") && card) {
            card.after(form.querySelector(".autosave-status"), form.querySelector("[data-autosave-error]"));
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
            if (!form.classList.contains("is-dirty")) markSaved(form);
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
                    showError(form, form.gymChanged, xhr.status === 400 && xhr.responseText ? xhr.responseText : t("Something went wrong ({0}). Try again.", xhr.status));
                }
                return;
            }
            form.classList.add("is-unsaved");
        });
    }

    function sendNow(form) {
        if (!form.checkValidity()) return Promise.resolve();
        form.classList.remove("is-dirty");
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
            } else if (response.status === 400) {
                showError(form, form.gymChanged, await response.text());
            } else if (response.status >= 500 || response.status === 429) {
                form.classList.add("is-unsaved");
            }
        }).catch(() => form.classList.add("is-unsaved")).finally(() => form.classList.remove("is-saving"));
    }

    // nav.js awaits this before it leaves the page; at most 3 seconds, so a dead connection never traps the user.
    window.gymFlushEdits = () => {
        const forms = Array.from(document.querySelectorAll(AUTOSAVE + ".is-dirty, " + AUTOSAVE + ".is-saving"));
        if (forms.length === 0) return Promise.resolve();
        const sent = Promise.allSettled(forms.map(async form => {
            await form.gymSaveRequest;
            if (form.isConnected && form.classList.contains("is-dirty")) await sendNow(form);
        }));
        return Promise.race([sent, new Promise((resolve) => setTimeout(resolve, 3000))]);
    };
    window.addEventListener("pagehide", () => {
        document.querySelectorAll(AUTOSAVE + ".is-dirty").forEach((form) => sendNow(form).catch(() => {}));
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
        const search = document.querySelector("[data-filter]");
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
        if (changeRow.matches("[data-card]")) cardFoodPicked(changeRow, pick.dataset);
        setRowFood(changeRow, pick.dataset.candidate, pick.dataset);
        // Another food entirely: the cooked-or-dry question was about the old one.
        changeRow.querySelector("[data-state-choice]")?.remove();
        const notes = [];
        // A counted amount ("две закуски") follows the new food's piece, pack or serving weight, unless the grams were edited.
        const gramsInput = changeRow.querySelector('input[name$="Grams"]');
        const count = Number(changeRow.dataset.amountCount);
        if (count > 0 && Number(gramsInput.value.replace(",", ".")) === Number(changeRow.dataset.amountGrams)) {
            const of = changeRow.dataset.amountOf || "piece";
            const weight = Number(pick.dataset[of] || 0);
            const millilitres = pick.dataset.unit === "ml" && !changeRow.closest('[data-module="recipe-editor"]');
            if (weight > 0) {
                const grams = String(Math.round(count * weight * 10) / 10);
                gramsInput.value = grams;
                changeRow.dataset.amountGrams = grams;
                changeRow.dataset.unitGrams = String(weight);
                syncCountStepper(changeRow);
                clearAmountGuess(changeRow);
                const formats = millilitres
                    ? { pack: "{0} × a pack of {1} ml", serving: "{0} × a serving of {1} ml", piece: "{0} × a piece of {1} ml" }
                    : { pack: "{0} × a pack of {1} g", serving: "{0} × a serving of {1} g", piece: "{0} × a piece of {1} g" };
                notes.push(t(formats[of] || formats.piece, String(count), String(weight)));
            } else {
                notes.push(t(millilitres ? "Check the amount in ml." : of === "pack" ? "The pack size isn't known, so check the grams."
                    : of === "serving" ? "No serving size for this food, so check the grams." : "No weight per piece for this food, so check the grams."));
            }
        }
        if (pick.dataset.estimated === "true") {
            notes.push(t("These values are estimated from the recipe, not read from a label."));
        }
        showChosenFood(changeRow, { name: pick.dataset.name, status: pick.dataset.status, kcal: pick.dataset.kcal, protein: pick.dataset.protein, notes, unit: pick.dataset.unit, amountGrams: changeRow.dataset.amountGrams, source: pick.dataset.source });
        // The live totals beside the grams follow (the input handler above).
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

    // The weekly rate only applies to a cut or bulk (SPEC 10): for Maintain the row is hidden (app.css) and the field
    // disabled, so it is neither required nor sent; otherwise it is required, with a typical rate as the hint.
    const syncRate = (form) => {
        const rate = form.querySelector("[data-rate-row] input");
        const goal = form.elements.goal && form.elements.goal.value;
        if (!rate || !goal) {
            return;
        }
        rate.disabled = goal === "Maintain";
        rate.max = goal === "Bulk" ? "0.5" : "1";
        if (rate.disabled) rate.setCustomValidity("");
        else validateDecimal(rate);
        rate.required = !rate.disabled;
        rate.placeholder = rate.dataset["hint" + goal] || "";
    };
    const syncRates = () => document.querySelectorAll("form:has([data-rate-row])").forEach(syncRate);
    document.addEventListener("change", (event) => {
        if (event.target.name === "goal" && event.target.form) {
            const form = event.target.form;
            syncRate(form);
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

    // A one-line text area (a food name that wraps to fit): Enter doesn't add a line break.
    document.addEventListener("keydown", (event) => {
        if (event.key === "Enter" && event.target.matches && event.target.matches("textarea[data-one-line]")) {
            event.preventDefault();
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

    // Live per-row totals on the food confirmation list and portion forms.
    document.addEventListener("input", (event) => {
        const row = event.target.closest("[data-per100]");
        if (!row) {
            return;
        }
        // Clear the guessed-amount highlight once the user edits the grams directly.
        if (event.isTrusted && event.target.matches('input[name$=".Grams"]')) {
            clearAmountGuess(row);
        }
        const grams = parseFloat(((row.querySelector('input[name$="Grams"], input[name="grams"]') || {}).value || "").replace(",", ".")) || 0;
        const per = row.matches("[data-row]")
            ? ["Kcal", "Protein"].map(name => Number(row.querySelector(`[name$=".${name}"]`).value.replace(",", ".")) || 0)
            : row.dataset.per100.split(",").map(Number);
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
                const g = parseFloat((item.querySelector('input[name="grams"]').value || "").replace(",", ".")) || 0;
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
        const grams = parseFloat((event.target.value || "").replace(",", "."));
        const was = Number(stats.dataset.grams);
        const f = grams > 0 && was > 0 ? grams / was : 1;
        stats.querySelectorAll("[data-stat]").forEach(stat => {
            stat.textContent = String(Math.round(Number(stat.dataset.stat) * f));
        });
    });

    function clearAmountGuess(row) {
        row.dataset.amountConfirmed = "1";
        row.querySelector("[data-grams-wrap]")?.classList.remove("is-guess");
        const guess = row.querySelector("[data-amount-guess]");
        if (guess) guess.hidden = true;
    }

    function formatCount(units, of) {
        const n = String(units);
        if (of === "pack") return units === 1 ? t("1 pack") : t("{0} packs", n);
        if (of === "serving") return units === 1 ? t("1 srv") : t("{0} srvs", n);
        return units === 1 ? t("1 pc") : t("{0} pcs", n);
    }

    function syncCountStepper(row) {
        const stepper = row.querySelector("[data-count-stepper]");
        if (!stepper) return;
        const count = Number(row.dataset.amountCount);
        const unitGrams = Number(row.dataset.unitGrams);
        if (!(count > 0 && unitGrams > 0)) return;
        const step = Number.isInteger(count) ? 1 : 0.5;
        const label = stepper.querySelector("[data-count-label]");
        if (label) label.textContent = formatCount(count, row.dataset.amountOf || "piece");
        const down = stepper.querySelector('[data-step="-1"]');
        const up = stepper.querySelector('[data-step="1"]');
        if (down) down.disabled = count <= step;
        if (up) up.disabled = count >= 100 || Math.round((count + step) * unitGrams * 10) / 10 > 3000;
    }

    // Counted-row piece/pack/serving stepper: adjusts count and grams in one tap.
    document.addEventListener("click", (event) => {
        const button = event.target.closest("[data-count-stepper] [data-step]");
        if (!button || button.disabled) return;
        const row = button.closest(".result");
        if (!row) return;
        const count = Number(row.dataset.amountCount);
        const unitGrams = Number(row.dataset.unitGrams);
        const dir = Number(button.dataset.step);
        if (!(count > 0 && unitGrams > 0 && (dir === 1 || dir === -1))) return;
        const step = Number.isInteger(count) ? 1 : 0.5;
        const nextCount = Math.round((count + dir * step) * 10) / 10;
        if (nextCount < step || nextCount > 100) return;
        const nextGrams = Math.round(nextCount * unitGrams * 10) / 10;
        if (!(nextGrams > 0 && nextGrams <= 3000)) return;
        const gramsInput = row.querySelector('input[name$=".Grams"]');
        if (!gramsInput || gramsInput.readOnly) return;
        const oldPrefix = `${count} × `;
        row.querySelectorAll(".result-notes [data-note]").forEach((note) => {
            if (note.textContent.startsWith(oldPrefix)) {
                note.textContent = `${nextCount} × ` + note.textContent.slice(oldPrefix.length);
            }
        });
        gramsInput.value = String(nextGrams);
        row.dataset.amountCount = String(nextCount);
        row.dataset.amountGrams = String(nextGrams);
        syncCountStepper(row);
        clearAmountGuess(row);
        gramsInput.dispatchEvent(new Event("input", { bubbles: true }));
    });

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
            name: d.name, status: d.status, kcal: d.kcal, protein: d.protein, amountGrams: row.dataset.amountGrams, state: d.state, source: row.dataset.source,
            notes: [t(d.state === "cooked" ? "Counted as weighed after cooking." : "Counted as weighed before cooking.")],
        });
        row.querySelector('input[name$="Grams"]').dispatchEvent(new Event("input", { bubbles: true }));
    });

    function showChosenFood(row, match) {
        row.dataset.chosenFood = JSON.stringify(match);
        if (match.amountGrams) row.dataset.amountGrams = match.amountGrams;
        if (match.unit && !row.closest('[data-module="recipe-editor"]')) {
            row.classList.toggle("in-millilitres", match.unit === "ml");
        }
        // A restored review shows the cooked-or-dry answer it was left on; another food picked has no such question.
        if (!match.state) {
            row.querySelector("[data-state-choice]")?.remove();
            row.querySelector("[data-amount-hint]")?.remove();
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
        const anchor = row.querySelector("[data-notes-anchor]") || row.querySelector("[data-change-food]");
        for (const text of match.notes || []) {
            const span = document.createElement("span");
            span.dataset.note = "";
            span.textContent = text;
            anchor.before(span);
        }
        const chip = row.querySelector("[data-chip]");
        if (row.matches("[data-card]")) {
            // A card names where the food is from; "Your usual" or "Check match" were about the old food.
            chip.hidden = true;
            if (match.source) row.dataset.source = match.source;
            // A drink stays in ml on any food, 1 ml taken as 1 g; otherwise the food's own unit.
            if (match.unit) {
                const ml = match.unit === "ml" || row.dataset.liquid === "true";
                row.classList.toggle("in-millilitres", ml);
                row.querySelector("[data-unit-field]").value = ml ? "Millilitres" : "Grams";
            }
            renderCard(row);
            return;
        }
        chip.className = "chip good";
        chip.textContent = t("Database");
    }

    // ---- Check foods cards (SPEC 7). The grams field is the amount; the count is read from it and the weight of one
    // piece, pack or serving (ReviewQuantity in Plate.Core, which this mirrors), so the two never disagree. ----

    const decimal = (value) => Number(String(value ?? "").trim().replace(",", "."));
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
    const SOURCES = {
        ai: ["AI estimate", "There's no match in USDA or your foods, so these numbers are the AI's estimate. Compare them with the label if you can."],
        usda: ["USDA", "Source: USDA FoodData Central."],
        mine: ["Your food", "Source: your saved foods."],
        off: ["Open Food Facts", "Source: Open Food Facts."],
        db: ["Database", "Source: the app's food database."],
    };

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
        const [label, sourceNote] = SOURCES[row.dataset.source] || SOURCES.db;
        row.querySelector("[data-source-label]").textContent = t(label);
        row.querySelector("[data-source-note]").textContent = t(sourceNote);
    }

    // The bar under the list: how many foods will be saved and their calories; Save waits for at least one.
    function renderReviewTotals(form) {
        let foods = 0;
        let kcal = 0;
        form.querySelectorAll("[data-card]").forEach((row) => {
            if (!row.querySelector('input[name$=".Include"]').checked) return;
            foods += 1;
            const grams = decimal(cardGramsInput(row).value);
            kcal += (decimal(row.querySelector('[name$=".Kcal"]').value) || 0) * (grams > 0 ? grams : 0) / 100;
        });
        form.querySelector("[data-review-count]").textContent = foods === 0 ? t("Nothing selected") : foods === 1 ? t("1 food") : t("{0} foods", String(foods));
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
        clearAmountGuess(row);
        input.dispatchEvent(new Event("input", { bubbles: true }));
    });

    // Keep edits to the last few reviews in this tab. Only the signed-in owner can load the
    // corresponding form, and each review has its own server-generated request id.
    function reviewStorageKey() {
        return "plate.food-reviews." + document.documentElement.dataset.userId;
    }

    window.gymModule("food-review-saved", root => {
        const id = root.dataset.savedReview;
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

    // The recipe editor (SPEC 7 Food): its rows are Check foods rows, so Change food and the cooked-or-dry choice work
    // as there. Here: the dish's values per 100 g as the rows and the cooked weight change, the typed ingredients
    // cleared once they are rows, and Enter in the food search searching rather than saving the recipe.
    window.gymModule("recipe-editor", (form) => {
        const rows = form.querySelector("#recipe-rows");
        const summary = form.querySelector("[data-recipe-summary]");
        const empty = form.querySelector("[data-recipe-empty]");
        const number = (value) => Number(String(value || "").replace(",", "."));
        function update() {
            let grams = 0;
            let kcal = 0;
            let protein = 0;
            rows.querySelectorAll(".result").forEach((row) => {
                if (!row.querySelector('input[name$=".Include"]').checked) return;
                const g = number(row.querySelector('input[name$=".Grams"]').value);
                const [k, p] = ["Kcal", "Protein"].map(name => number(row.querySelector(`[name$=".${name}"]`).value) || 0);
                if (!(g > 0)) return;
                grams += g;
                kcal += k * g / 100;
                protein += p * g / 100;
            });
            empty.hidden = rows.querySelector(".result") !== null;
            const cooked = number(form.elements.yieldGrams.value);
            const weight = cooked > 0 ? cooked : grams;
            summary.textContent = grams > 0
                ? t("{0} kcal and {1} g protein per 100 g, {2} kcal in all", String(Math.round(kcal * 100 / weight)), (protein * 100 / weight).toFixed(1), String(Math.round(kcal)))
                : "";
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

    // Native Back can restore an old document without asking the server whether this review was saved.
    window.addEventListener("pageshow", event => {
        if (event.persisted && document.querySelector('[data-module="food-review"]')) location.reload();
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
                if (draft.amountConfirmed) clearAmountGuess(row);
                if (draft.count) {
                    row.dataset.amountCount = draft.count;
                    if (draft.unitGrams) row.dataset.unitGrams = draft.unitGrams;
                    if (draft.amountGrams) row.dataset.amountGrams = draft.amountGrams;
                    syncCountStepper(row);
                }
                if (draft.match) showChosenFood(row, draft.match);
                if (row.matches("[data-card]")) {
                    if ("unitGrams" in draft) row.dataset.unitGrams = draft.unitGrams || "";
                    if (draft.mode) row.dataset.mode = draft.mode;
                }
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
                amountConfirmed: row.dataset.amountConfirmed === "1",
                count: row.dataset.amountCount || null,
                unitGrams: row.dataset.unitGrams || null,
                amountGrams: row.dataset.amountGrams || null,
                mode: row.dataset.mode || null,
            }));
            try { sessionStorage.setItem(key, JSON.stringify(Object.fromEntries(Object.entries(drafts).slice(-8)))); } catch {}
        }
        const render = () => {
            rows.forEach(row => { if (row.matches("[data-card]")) renderCard(row); });
            renderReviewTotals(form);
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
        const onSubmit = () => controller?.abort();
        if (controller) {
            form.addEventListener("submit", onSubmit);
            const replaceNotes = (row, notes) => {
                const container = row.querySelector(".result-notes");
                const amountNotes = new Set(Array.from(row.querySelectorAll("[data-amount-note]")).map(n => n.textContent));
                container.querySelectorAll("[data-note]:not([data-amount-note])").forEach(n => n.remove());
                const anchor = container.querySelector("[data-notes-anchor], [data-change-food]");
                for (const text of notes || []) {
                    // On a card the source note already says the numbers are the AI's.
                    if (amountNotes.has(text) || (row.matches("[data-card]") && text === root.dataset.aiNote)) continue;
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
            form.removeEventListener("submit", onSubmit);
        };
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
