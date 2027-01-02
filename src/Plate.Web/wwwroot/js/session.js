// Set logging that survives bad gym signal, plus the rest timer (SPEC sections 7 and 8).
//
// A set is written to localStorage before it is sent, so closing the app or losing signal
// mid-request never loses it. Waiting sets go together in batches of up to 50, hedged within
// a 15-second deadline, retried with backoff and nudged immediately on reconnect, foreground,
// or any successful request. The server treats a repeated ClientId as the same set, so retries
// never duplicate.
(function () {
    "use strict";

    const queue = window.gymQueue("gym.pendingSets");
    const owner = document.documentElement.dataset.userId || "";
    const REST_KEY = "gym.restTimer.v2." + encodeURIComponent(owner);
    const BACKOFF_MS = [1000, 1000, 2000, 4000, 8000, 15000];
    const HEDGE_MS = [3000, 4000, 5000];
    const STUCK_MS = 1500;
    const SEND_TIMEOUT_MS = 15000;
    const now = () => (typeof performance !== "undefined" ? performance.now() : Date.now());
    let failures = 0;
    let retryTimer = null;
    let flight = null; // { ask, at } of the request on its way

    // Set while a session page is shown (the "session" page module below); the queue itself runs on every page.
    let sessionId = null;
    let sessionActive = false;
    let lastExerciseId = null;

    // Pure superset stepping rules, mirrored from Plate.Core.Training.SupersetRules (SPEC section 7).
    // Each slot is { logged, planned, rest }.
    function nextWorkingIndex(slots) {
        let best = -1;
        for (let i = 0; i < slots.length; i++) {
            if (slots[i].logged >= slots[i].planned) continue;
            if (best < 0 || slots[i].logged < slots[best].logged) best = i;
        }
        return best;
    }

    function restAfterWorkingSet(slots, loggedIndex) {
        if (loggedIndex < 0 || loggedIndex >= slots.length) return 0;
        const logged = slots[loggedIndex];
        if (slots.length < 2) return Math.max(0, logged.rest || 0);
        const round = logged.logged;
        for (let i = 0; i < slots.length; i++) {
            if (i !== loggedIndex && slots[i].logged < round && slots[i].logged < slots[i].planned) {
                return 0;
            }
        }
        let maxRest = 0;
        for (let i = 0; i < slots.length; i++) {
            if (i === loggedIndex || slots[i].logged >= round) {
                maxRest = Math.max(maxRest, slots[i].rest || 0);
            }
        }
        return maxRest;
    }

    window.gymSuperset = { nextWorkingIndex, restAfterWorkingSet };

    // ---- storage (private browsing or a full disk must not break logging) ----

    function read(key, fallback) {
        try {
            const raw = localStorage.getItem(key);
            return raw ? JSON.parse(raw) : fallback;
        } catch {
            return fallback;
        }
    }

    function write(key, value) {
        try {
            if (value === null) {
                localStorage.removeItem(key);
            } else {
                localStorage.setItem(key, JSON.stringify(value));
            }
        } catch {
            // Nothing more we can do; the in-flight request may still succeed.
        }
    }

    const loadQueue = queue.load;
    const saveQueue = queue.save;

    // Shown once while a send keeps failing the same way, not on every retry.
    let told = null;
    function tellOnce(message) {
        if (told !== message) {
            told = message;
            toast(message);
        }
    }

    // ---- queue ----

    function rowFor(clientId) {
        return document.querySelector(`form.set-row[data-client-id="${clientId}"]`);
    }

    function markPending(form, item) {
        form.classList.add("pending");
        // Looks logged straight away; "Waiting for signal" only appears if the server hasn't answered soon.
        setTimeout(() => {
            if (form.isConnected && form.classList.contains("pending")) {
                form.classList.add("is-waiting");
            }
        }, navigator.onLine ? 1500 : 0);
        form.dataset.clientId = item.clientId;
        form.querySelector('input[name="clientId"]').value = item.clientId;
        form.querySelector('input[name="weightKg"]').value = item.weightKg;
        form.querySelector('input[name="reps"]').value = item.reps;
        const right = form.querySelector('input[name="repsRight"]');
        if (right) right.value = item.repsRight ?? item.reps;
        const rpe = form.querySelector('select[name="rpe"]');
        if (rpe && item.rpe) {
            rpe.value = item.rpe;
        }
        form.querySelectorAll("input, select, button").forEach((el) => { el.disabled = true; });
    }

    // A set that is sent straight away is in the queue only for the round trip. The banner is for sets that are really
    // waiting: it shows at once when offline, otherwise only if something is still unsent after a moment (as long as
    // a row waits before it says "Waiting for signal"). Shown for every log, it pushed the page down and back up.
    const STATUS_GRACE_MS = 1500;
    let statusTimer = null;

    function updateStatus(late) {
        const status = document.getElementById("queue-status");
        if (!status) {
            return;
        }

        const count = loadQueue().length;
        if (count === 0 && statusTimer) {
            clearTimeout(statusTimer);
            statusTimer = null;
        }
        if (count > 0 && status.hidden && navigator.onLine && !late) {
            statusTimer ??= setTimeout(() => {
                statusTimer = null;
                updateStatus(true);
            }, STATUS_GRACE_MS);
            return;
        }
        status.hidden = count === 0;
        status.textContent = !queue.durable && count > 0
            ? t("This browser can't save pending changes. Keep this page open until they are sent.")
            : count === 1
            ? t("1 set is saved on this phone and will send when the connection is back.")
            : t("{0} sets are saved on this phone and will send when the connection is back.", count);
    }

    function toast(message) {
        if (window.gymToast) {
            window.gymToast(message);
        }
    }

    let sending = null;

    // The connection may be back: an attempt sent before that can be lost without an error, so it is replaced.
    async function kick() {
        failures = 0;
        if (flight && now() - flight.at > STUCK_MS) {
            flight.at = now();
            flight.ask();
        }
        return flush();
    }

    function flush() {
        if (sending || !queue.active()) return sending || Promise.resolve();
        if (retryTimer) {
            clearTimeout(retryTimer);
            retryTimer = null;
        }
        sending = (async () => {
            await null;
            // Each item is tried once per drain, so one that stays queued can't loop.
            const attempted = new Set();
            try {
                while (queue.active()) {
                    const items = loadQueue().filter(q => !attempted.has(q.clientId)).slice(0, 50);
                    if (!items.length) break;
                    items.forEach((item) => attempted.add(item.clientId));
                    if (await (items.length > 1 ? sendMany(items) : send(items[0])) === "stop") break;
                }
            } finally {
                sending = null;
                updateStatus();
                if (queue.active() && loadQueue().length) {
                    // Something is still here, for whatever reason, so something must come back for it.
                    // A lost attempt already waited; one refused at once (no network, a deploy) waits a little.
                    const wait = BACKOFF_MS[Math.min(failures, BACKOFF_MS.length - 1)];
                    failures++;
                    retryTimer = setTimeout(() => {
                        retryTimer = null;
                        flush();
                    }, wait);
                } else {
                    failures = 0;
                }
            }
        })();
        return sending;
    }

    // One batch on its way at a time. While it is unanswered the same request is sent again beside it (the server
    // knows a ClientId it has), so a lost one costs 3 s and a slow answer still counts, within a 15 s total deadline.
    function post(url, body) {
        return new Promise((resolve) => {
            const controllers = new Set();
            let done = false;
            let n = 0;
            let open = 0;
            let hedge = null;
            let deadline = null;

            const end = (value, winner = null) => {
                if (done) return;
                done = true;
                if (deadline) {
                    clearTimeout(deadline);
                    deadline = null;
                }
                if (hedge) {
                    clearTimeout(hedge);
                    hedge = null;
                }
                flight = null;
                for (const c of controllers) {
                    if (c !== winner) c.abort();
                }
                controllers.clear();
                resolve(value);
            };

            const ask = () => {
                if (done) return;
                if (!queue.active()) return end(null);
                const attempt = n++;
                open++;
                if (hedge) {
                    clearTimeout(hedge);
                    hedge = null;
                }
                if (attempt < HEDGE_MS.length) {
                    hedge = setTimeout(ask, HEDGE_MS[attempt]);
                }
                const controller = new AbortController();
                controllers.add(controller);
                fetch(url, {
                    method: "POST",
                    credentials: "same-origin",
                    headers: {
                        "Content-Type": "application/x-www-form-urlencoded",
                        "RequestVerificationToken": window.gymToken(),
                        "HX-Request": "true",
                        ...queue.headers(),
                    },
                    body,
                    signal: controller.signal,
                }).then(async (response) => {
                    // Keep the deadline through body reading, before changing the durable queue. The server may already
                    // have saved a set when its response stalls; retrying the same ClientId is safe.
                    const html = response.ok || response.status === 400 ? await response.text() : undefined;
                    return { response, html };
                }).then(
                    (answer) => {
                        if (done) return;
                        if (!queue.active()) return end(null);
                        end(answer, controller);
                    },
                    () => {
                        if (done) return;
                        controllers.delete(controller);
                        if (--open === 0) end(null);
                    }
                );
            };

            deadline = setTimeout(() => end(null), SEND_TIMEOUT_MS);
            flight = { ask, at: now() };
            ask();
        });
    }

    function handleAuthOrConflict(status) {
        if (status === 401) {
            if (!queue.durable) {
                // Navigating to login would destroy the only copy of a queue held in memory.
                tellOnce(t("This session expired. Sign in again in another tab, then return here to send pending changes."));
                return "stop";
            }
            // Signed out. Keep the queue; it sends after logging back in.
            window.location.href = "/account/login?returnUrl=" + encodeURIComponent(window.location.pathname);
            return "stop";
        }

        if (status === 409) {
            if (queue.durable) {
                queue.pause();
                toast(t("Your sign-in changed. Reload this page before sending pending changes."));
            } else {
                tellOnce(t("Your sign-in changed. Sign back into this account in another tab, then return here to send pending changes."));
            }
            return "stop";
        }

        return null;
    }

    async function sendMany(items) {
        const body = new URLSearchParams();
        items.forEach((item, i) => {
            for (const k of ["clientId", "sessionExerciseId", "weightKg", "reps", "completedAt"]) {
                body.set(`sets[${i}].${k}`, String(item[k]));
            }
            body.set(`sets[${i}].isWarmup`, item.isWarmup ? "true" : "false");
            if (item.repsRight != null) body.set(`sets[${i}].repsRight`, item.repsRight);
            if (item.rpe) body.set(`sets[${i}].rpe`, item.rpe);
        });
        const answer = await post("/train/sets/batch", body);
        if (!answer) return "stop";
        const { response, html } = answer;
        if (!response.ok) {
            const handled = handleAuthOrConflict(response.status);
            if (handled) return handled;
            // Older server during a rolling deploy (404/405), or whole-batch validation error (400):
            // fall back to single-set sends so valid sets still get through.
            if (response.status === 400 || response.status === 404 || response.status === 405) {
                for (const item of items) {
                    if (!queue.active()) return "stop";
                    if (await send(item) === "stop") return "stop";
                }
                return "next";
            }
            return "stop"; // server error: try again later
        }
        const holder = document.createElement("div");
        holder.innerHTML = html || "";
        let settled = 0;
        for (const el of Array.from(holder.children)) {
            const item = items.find((i) => i.clientId === el.dataset.batch);
            if (item) {
                settled++;
                settle(item, Number(el.dataset.status), el.dataset.status === "200" ? el.innerHTML : el.dataset.error);
            }
        }
        return settled > 0 ? "next" : "stop";
    }

    const hasSessionSets = id => loadQueue().some(item => item.sessionId === id);
    function kickWithin5s() {
        let timer = null;
        return Promise.race([
            kick(),
            new Promise((r) => { timer = setTimeout(r, 5000); }),
        ]).finally(() => { if (timer) clearTimeout(timer); });
    }
    window.gymFlushSets = async () => {
        const id = sessionId;
        if (id === null || !hasSessionSets(id)) return true;
        await kickWithin5s();
        return !hasSessionSets(id);
    };

    // A swap keeps the sets already logged with the exercise they were done on, which the server can only do for sets
    // it has. So sets of that exercise still waiting on the phone are sent first, as before finishing (SPEC 7).
    document.addEventListener("click", async (event) => {
        const link = event.target.closest("a[data-swap-exercise]");
        if (!link || link.dataset.sent === "true") {
            if (link) delete link.dataset.sent;
            return;
        }
        const slot = Number(link.closest(".exercise")?.id.replace("ex-", ""));
        const waiting = () => loadQueue().some((q) => q.sessionExerciseId === slot);
        if (!waiting()) return;
        event.preventDefault();
        event.stopImmediatePropagation();
        await kickWithin5s();
        if (waiting()) {
            toast(t("Some sets are still waiting to send. Try swapping again when you have signal."));
            return;
        }
        link.dataset.sent = "true";
        link.click();
    }, true);

    function removeFromQueue(clientId) {
        window.gymForgetTabs?.();
        saveQueue(loadQueue().filter((q) => q.clientId !== clientId));
    }

    // Returns "next" to carry on with the queue or "stop" to wait for the next retry.
    async function send(item) {
        const body = new URLSearchParams({
            clientId: item.clientId,
            sessionExerciseId: String(item.sessionExerciseId),
            weightKg: String(item.weightKg),
            reps: String(item.reps),
            isWarmup: item.isWarmup ? "true" : "false",
            completedAt: item.completedAt,
        });
        if (item.repsRight != null) body.set("repsRight", item.repsRight);
        if (item.rpe) body.set("rpe", item.rpe);

        const answer = await post("/train/sets", body);
        if (!answer) return "stop";
        const { response, html } = answer;
        if (response.status === 400 && (response.headers?.get("content-type") || "").startsWith("text/html")) {
            // The error page, not a refused set: this page's antiforgery token is stale. The set stays until a reload.
            tellOnce(t("Your sign-in changed. Reload this page before sending pending changes."));
            return "stop";
        }
        if (response.ok || response.status === 400 || response.status === 404) {
            return settle(item, response.ok ? 200 : response.status, html);
        }

        return handleAuthOrConflict(response.status) || "stop"; // server error: try again later
    }

    function settle(item, status, html) {
        if (status === 200) {
            told = null;
            removeFromQueue(item.clientId);
            const row = rowFor(item.clientId);
            if (row) {
                const holder = document.createElement("div");
                holder.innerHTML = (html || "").trim();
                const fresh = holder.firstElementChild;
                if (fresh) {
                    row.replaceWith(fresh);
                    if (window.htmx) {
                        window.htmx.process(fresh);
                    }
                }
            }
            return "next";
        }

        if (status === 400 || status === 404) {
            // Will never succeed: invalid values, or the exercise was removed. Drop it and say so.
            removeFromQueue(item.clientId);
            const row = rowFor(item.clientId);
            if (row) openCard(groupCardOf(row));
            if (row?.hasAttribute("data-pending-overflow")) {
                row.remove();
            } else if (row) {
                row.classList.remove("pending");
                row.querySelectorAll("input, select, button").forEach((el) => { el.disabled = false; });
            }
            row?.classList.remove("is-waiting");
            toast(status === 400 ? html || t("That set was not valid.") : t("That set's exercise no longer exists."));
            return "next";
        }

        return "stop";
    }

    // Suggested values are placeholders until the set is logged; an untouched field takes the suggestion.
    // This runs on the tap (and on Enter, which clicks the submit button) because the browser checks
    // required fields before the submit event fires.
    function fillSuggestions(form) {
        const right = form.querySelector('input[name="repsRight"]');
        if (right?.dataset.carriedRight && !right.value && !form.elements.reps.value) {
            right.value = right.dataset.carriedRight;
        }
        form.querySelectorAll("input[data-suggested]").forEach((input) => {
            if (input.value === "" && input.dataset.suggested) {
                input.value = input.dataset.suggested;
            }
        });
    }

    document.addEventListener("click", (event) => {
        const button = event.target.closest("form[data-log-set] button[type=submit]");
        if (button) {
            if (hold && hold.row === button.form) stopHold();
            fillSuggestions(button.form);
        }
    }, true);

    document.addEventListener("input", (event) => {
        if (event.target.name !== "reps") return;
        const right = event.target.form?.elements.repsRight;
        if (right) right.placeholder = event.target.value || right.dataset.carriedRight || event.target.placeholder;
    });

    // An existing draft keeps its rating while the optional column is turned off.
    function draftRating(row) {
        return (row.querySelector('select[name="rpe"]')?.value ?? row.dataset.draftRpe) || undefined;
    }

    function logSet(form) {
        fillSuggestions(form);
        if (!form.reportValidity()) {
            return;
        }
        form.classList.add("just-done");

        const item = {
            clientId: form.querySelector('input[name="clientId"]').value,
            sessionId,
            slot: Array.from(form.parentElement.children).indexOf(form),
            sessionExerciseId: Number(form.querySelector('input[name="sessionExerciseId"]').value),
            // A comma typed on the Bulgarian keypad is stored with a dot, like every number in the app.
            weightKg: form.querySelector('input[name="weightKg"]').value.trim().replace(",", "."),
            // Seconds in a timed exercise; the server knows which it is.
            reps: form.querySelector('input[name="reps"]').value,
            repsRight: form.querySelector('input[name="repsRight"]')?.value || undefined,
            rpe: draftRating(form),
            isWarmup: form.querySelector('input[name="isWarmup"]').value === "true",
            completedAt: new Date().toISOString(),
        };

        const pending = loadQueue();
        if (!pending.some((q) => q.clientId === item.clientId)) {
            pending.push(item);
            saveQueue(pending);
        }

        markPending(form, item);
        // The row's draft goes with it, or a reload would show the row as typed but not logged, beside the waiting set.
        saveDrafts(form.parentElement);
        updateStatus();

        if (!item.isWarmup) {
            carryOver(form, item);
            const exercise = form.closest(".exercise");
            const groupCard = groupCardOf(form);
            if (exercise) lastExerciseId = exercise.id;
            const restSeconds = restSecondsFor(exercise, groupCard);
            if (restSeconds > 0) {
                startRest(restSeconds, exercise);
            } else if (groupCard?.classList.contains("superset-card")) {
                // Mid-round in a superset: clear any leftover timer so the next exercise is right up.
                clearRest();
            }
            if (groupCard) advanceFrom(groupCard);
        }

        refreshSession();
        kick();
    }

    // Without a progression suggestion, the rows after a logged set start from it (SPEC 7): an untouched row then
    // logs the same weight and reps. Rows filled this way (data-carried) follow the latest set; real suggestions stay.
    function carryOver(form, item) {
        for (let row = form.nextElementSibling; row; row = row.nextElementSibling) {
            if (!row.matches("form[data-log-set]:not(.pending)")) {
                continue;
            }
            const kg = row.querySelector('input[name="weightKg"]');
            if (kg.dataset.suggested && row.dataset.carried !== "true") {
                continue;
            }
            row.dataset.carried = "true";
            const reps = row.querySelector('input[name="reps"]');
            const right = row.querySelector('input[name="repsRight"]');
            if (right) {
                right.dataset.carriedRight = item.repsRight ?? item.reps;
                right.placeholder = reps.value || right.dataset.carriedRight;
            }
            [[kg, item.weightKg], [reps, item.reps]].forEach(([input, value]) => {
                input.placeholder = value;
                input.dataset.suggested = value;
            });
        }
    }

    // Put sets still waiting in the queue back on the page after a reload or relaunch.
    function restorePending() {
        if (!sessionId) {
            return;
        }

        const queue = loadQueue();
        const drafts = read(DRAFTS_KEY, {});
        const cutoff = Date.now() - DRAFT_DAYS * 86400000;
        const kept = [];
        for (const item of queue) {
            const existing = rowFor(item.clientId);
            if (existing && existing.classList.contains("done")) {
                continue; // already saved on the server; the response was just lost
            }
            kept.push(item);
            if (item.sessionId !== sessionId || existing) {
                continue;
            }

            const container = document.getElementById((item.isWarmup ? "warmups-" : "rows-") + item.sessionExerciseId);
            if (!container) continue;
            const rows = Array.from(container.children);
            const vacant = (row, i) => row?.matches("form[data-log-set]:not(.pending)")
                && !(drafts[draftKey(container, i)]?.at > cutoff);
            const preferred = Number.isInteger(item.slot) && vacant(rows[item.slot], item.slot) ? rows[item.slot] : null;
            let blank = preferred || rows.find(vacant);
            if (!blank) {
                const template = document.getElementById(container.closest(".unilateral") ? "pending-unilateral-row" : "pending-set-row");
                blank = template.content.firstElementChild.cloneNode(true);
                blank.dataset.pendingOverflow = "";
                blank.classList.toggle("warmup", item.isWarmup);
                blank.elements.sessionExerciseId.value = item.sessionExerciseId;
                blank.elements.isWarmup.value = String(item.isWarmup);
                container.append(blank);
            }
            markPending(blank, item);
            if (!item.isWarmup) carryOver(blank, item);
        }
        saveQueue(kept);
        updateStatus();
    }

    document.addEventListener("submit", (event) => {
        const form = event.target.closest("form[data-log-set]");
        if (form) {
            event.preventDefault();
            unlockAudio();
            keepAwake();
            logSet(form);
        }
    });

    // ---- row numbers and values typed into rows not logged yet (SPEC 7 and 8) ----
    // The server numbers a whole card; a row that arrives alone (logged, deleted, added, removed) is put back in order here.
    // What is typed into a row before it is logged is kept on the phone by the row's place in its card, so a reload or
    // a page swap (Move up, Swap) puts it back.

    const DRAFTS_KEY = "gym.setDrafts.v2." + encodeURIComponent(owner);
    const DRAFT_DAYS = 2;

    function renumber(rows) {
        const last = lastSets(rows.closest(".exercise"));
        Array.from(rows.children).forEach((row, i) => {
            const n = row.querySelector(".set-n");
            if (n) {
                n.textContent = String(i + 1);
            }
            const cell = row.querySelector("[data-set-last]");
            if (cell && last) {
                cell.textContent = !last[i] ? "" : last[i][0] ? `${last[i][0]} × ${last[i][1]}` : last[i][1];
            }
        });
    }

    // The same exercise's working sets last time, [kg, reps] each (no kg for a hold without weight), for the Last column (rows sent alone come without it).
    function lastSets(card) {
        try {
            return card && card.dataset.last ? JSON.parse(card.dataset.last) : null;
        } catch {
            return null;
        }
    }

    function draftKey(rows, index) {
        return `${sessionId}:${rows.id}:${index}`;
    }

    // Rewrites one card's drafts from what is on screen, so they follow the rows when one is removed.
    function saveDrafts(rows) {
        if (!sessionId || !rows.id) {
            return;
        }
        const drafts = read(DRAFTS_KEY, {});
        const prefix = `${sessionId}:${rows.id}:`;
        Object.keys(drafts).filter((k) => k.startsWith(prefix)).forEach((k) => { delete drafts[k]; });
        Array.from(rows.children).forEach((row, i) => {
            if (!row.matches("form[data-log-set]:not(.pending)")) {
                return;
            }
            const kg = row.querySelector('input[name="weightKg"]').value;
            const reps = row.querySelector('input[name="reps"]').value;
            const rpe = draftRating(row);
            const repsRight = row.querySelector('input[name="repsRight"]')?.value || undefined;
            if (kg !== "" || reps !== "" || repsRight || rpe) {
                drafts[draftKey(rows, i)] = { kg, reps, repsRight, rpe, at: Date.now() };
            }
        });
        write(DRAFTS_KEY, Object.keys(drafts).length ? drafts : null);
    }

    function restoreDrafts() {
        const drafts = read(DRAFTS_KEY, {});
        const cutoff = Date.now() - DRAFT_DAYS * 86400000;
        Object.keys(drafts).filter((k) => !(drafts[k].at > cutoff)).forEach((k) => { delete drafts[k]; });
        write(DRAFTS_KEY, Object.keys(drafts).length ? drafts : null);
        document.querySelectorAll(".rows.working, .rows.warmups").forEach((rows) => {
            Array.from(rows.children).forEach((row, i) => {
                const draft = drafts[draftKey(rows, i)];
                if (!draft || !row.matches("form[data-log-set]:not(.pending)")) {
                    return;
                }
                const kg = row.querySelector('input[name="weightKg"]');
                const reps = row.querySelector('input[name="reps"]');
                kg.value = kg.value || draft.kg;
                reps.value = reps.value || draft.reps;
                const right = row.querySelector('input[name="repsRight"]');
                if (right) {
                    right.value = right.value || draft.repsRight || "";
                    right.placeholder = reps.value || right.dataset.carriedRight || reps.placeholder;
                }
                const rpe = row.querySelector('select[name="rpe"]');
                if (draft.rpe) {
                    if (rpe) rpe.value = draft.rpe;
                    else row.dataset.draftRpe = draft.rpe;
                }
            });
        });
    }

    document.addEventListener("input", (event) => {
        const row = event.target.closest("form[data-log-set]");
        if (hold && hold.input === event.target) endHold(); // typed over: what was typed stays
        if (row && row.parentElement) {
            saveDrafts(row.parentElement);
            if (document.getElementById("rest-timer")?.hidden === false) showNext();
        }
        if (event.target.closest("form.set-row")) refreshSession();
    });

    // Rows come and go through htmx swaps whose events fire on elements that may already be gone, so watch the cards.
    let rowsObserver = null;
    function watchRows() {
        rowsObserver = new MutationObserver((records) => {
            const changed = new Set(records.map((r) => r.target.closest && r.target.closest(".rows")).filter(Boolean));
            changed.forEach((rows) => {
                if (rows.classList.contains("working")) {
                    renumber(rows);
                }
                saveDrafts(rows);
            });
            if (document.getElementById("rest-timer")?.hidden === false) showNext();
            refreshSession();
        });
        document.querySelectorAll(".rows").forEach((rows) => rowsObserver.observe(rows, { childList: true }));
    }

    window.addEventListener("online", kick);
    window.addEventListener("gym:reached", () => { if (loadQueue().length) kick(); });
    window.addEventListener("pageshow", kick);
    document.addEventListener("visibilitychange", () => {
        if (document.visibilityState === "visible") {
            kick();
            keepAwake();
            ensureTicking();
        } else if (restActive) {
            ensureTicking();
            alertAtEnd();
        }
    });
    document.body.addEventListener("htmx:afterRequest", (event) => {
        if (event.detail.successful) {
            kick();
        }
    });

    // ---- rest timer ----
    // Remaining time is always computed from the stored end time: iOS pauses timers in the background.

    let audio = null;

    function unlockAudio() {
        // iOS only lets audio start from a tap, so create and resume the context on the check button.
        try {
            audio = audio || new (window.AudioContext || window.webkitAudioContext)();
            if (audio.state === "suspended" || audio.state === "interrupted") {
                audio.resume().catch(() => {});
            }
        } catch {
            audio = null;
        }
    }

    function beep() {
        if (audio?.state !== "running") {
            return;
        }
        const start = audio.currentTime;
        [0, 0.25, 0.5].forEach((offset) => {
            const osc = audio.createOscillator();
            const gain = audio.createGain();
            osc.frequency.value = 880;
            gain.gain.setValueAtTime(0.0001, start + offset);
            gain.gain.exponentialRampToValueAtTime(0.4, start + offset + 0.02);
            gain.gain.exponentialRampToValueAtTime(0.0001, start + offset + 0.18);
            osc.connect(gain).connect(audio.destination);
            osc.start(start + offset);
            osc.stop(start + offset + 0.2);
        });
        if (navigator.vibrate) {
            navigator.vibrate([200, 100, 200]); // Android only; iOS has no vibration API
        }
    }

    // The screen flashes with the beep, for a loud gym where the beep is missed (iOS has no vibration). app.css draws the
    // three pulses, or one steady tint with reduced motion.
    const FLASH_MS = 1200;
    let flashTimer = 0;

    function flash() {
        const layer = document.getElementById("rest-flash");
        if (!layer || document.visibilityState !== "visible") {
            return;
        }
        clearTimeout(flashTimer);
        layer.hidden = false;
        flashTimer = setTimeout(() => { layer.hidden = true; }, FLASH_MS);
    }

    // `card` is the exercise just logged; Next starts looking from it.
    function startRest(seconds, card) {
        if (!sessionActive || !seconds) {
            return;
        }
        write(REST_KEY, { sessionId, end: Date.now() + seconds * 1000, total: seconds, beeped: false, exercise: card ? card.id : null });
        showNext();
        ensureTicking();
        alertAtEnd();
    }

    function clearRest() {
        write(REST_KEY, null);
        window.gymRestAlert?.clear();
        stopTicking();
        tick();
        if (window.gymSheet) {
            window.gymSheet.hide(document.getElementById("rest-sheet"));
        }
    }

    // A locked phone stops this page's timer, so the server sends a notification when the rest ends (push.js). It is
    // called off just before a rest ends in view, where the page beeps itself.
    const ALERT_OFF_MS = 3000;
    let restAlerts = false;

    function alertAtEnd() {
        const state = read(REST_KEY, null);
        if (restAlerts && state && state.sessionId === sessionId && state.end - Date.now() > 1000) {
            window.gymRestAlert?.set(sessionId, state.end, showNext());
        }
    }

    function restSheetOpen() {
        const sheet = document.getElementById("rest-sheet");
        return !!sheet && !sheet.hidden && !sheet.inert;
    }

    function prefersReducedMotion() {
        return !!window.matchMedia?.("(prefers-reduced-motion: reduce)")?.matches;
    }

    // Schedules the next timer update: animation frames only while the full-screen rest sheet is visible and
    // counting down (with reduced motion off); otherwise a single timeout aligned to the next second change
    // (or the end of the 4-second linger after 0:00). Timeouts keep firing in background tabs so the beep still runs.
    let restActive = false;
    let nextTickTimer = 0;
    let frameId = 0;
    let lastBarSecond = -1;

    function cancelPendingTick() {
        if (nextTickTimer) {
            clearTimeout(nextTickTimer);
            nextTickTimer = 0;
        }
        if (frameId) {
            cancelAnimationFrame(frameId);
            frameId = 0;
        }
    }

    function stopTicking() {
        restActive = false;
        cancelPendingTick();
        lastBarSecond = -1;
    }

    function scheduleNext(status) {
        cancelPendingTick();
        if (!status) {
            stopTicking();
            return;
        }
        restActive = true;
        if (document.visibilityState === "visible" && status.leftMs > 0 && restSheetOpen() && !prefersReducedMotion()) {
            frameId = requestAnimationFrame(step);
            return;
        }
        const delay = status.leftMs > 0
            ? ((status.leftMs - 1) % 1000) + 1 + 5
            : Math.min(1000, Math.max(10, status.end + 4000 - Date.now() + 10));
        nextTickTimer = setTimeout(() => {
            nextTickTimer = 0;
            step();
        }, delay);
    }

    function step() {
        frameId = 0;
        if (!restActive) {
            return;
        }
        scheduleNext(tick());
    }

    function ensureTicking() {
        lastBarSecond = -1;
        scheduleNext(tick());
    }

    // sheet:open and sheet:close don't bubble (motion.js), so capture them at document level to switch between
    // 1 Hz bar updates and 60 fps full-screen sheet updates as sheets open, close, or stack.
    document.addEventListener("sheet:open", () => {
        if (restActive) {
            ensureTicking();
        }
    }, true);
    document.addEventListener("sheet:close", () => {
        if (restActive) {
            ensureTicking();
        }
    }, true);

    // Updates the timer on screen; returns timing info while a rest is still running, else null.
    function tick() {
        const timer = document.getElementById("rest-timer");
        if (!timer) {
            return null;
        }

        const state = read(REST_KEY, null);
        if (!state || state.sessionId !== sessionId) {
            timer.hidden = true;
            return null;
        }

        const now = Date.now();
        // Clear a finished timer after a few seconds so it doesn't linger.
        if (now - state.end > 4000) {
            write(REST_KEY, null);
            stopTicking();
            timer.hidden = true;
            if (window.gymSheet) {
                window.gymSheet.hide(document.getElementById("rest-sheet"));
            }
            return null;
        }

        const leftMs = Math.max(0, state.end - now);
        if (restAlerts && leftMs > 0 && leftMs <= ALERT_OFF_MS && document.visibilityState === "visible") {
            window.gymRestAlert?.clear();
        }
        const remaining = Math.ceil(leftMs / 1000);
        const isDone = remaining === 0;
        const text = `${Math.floor(remaining / 60)}:${String(remaining % 60).padStart(2, "0")}`;
        const sheetOpen = restSheetOpen();
        const revealed = timer.hidden;
        if (revealed) {
            timer.hidden = false;
            showNext();
        }
        const timeEl = document.getElementById("rest-time");
        if (timeEl && timeEl.textContent !== text) {
            timeEl.textContent = text;
        }
        document.querySelectorAll("[data-rest-time]").forEach((el) => {
            if (el.textContent !== text) {
                el.textContent = text;
            }
        });
        // The ring empties as the rest runs out (circles use pathLength="1").
        // While the full-screen sheet is open, only its ring needs sub-second updates; keeping the docked bar's ring
        // to once a second avoids repainting its backdrop-filter 60 times a second behind the sheet.
        const left = state.total > 0 ? Math.min(1, leftMs / (state.total * 1000)) : 0;
        const offset = String(1 - left);
        const updateBarRing = !sheetOpen || revealed || remaining !== lastBarSecond;
        document.querySelectorAll("[data-rest-ring]").forEach((ring) => {
            if (!updateBarRing && timer.contains?.(ring)) {
                return;
            }
            if (ring.style.strokeDasharray !== "1 1") {
                ring.style.strokeDasharray = "1 1";
            }
            if (ring.style.strokeDashoffset !== offset) {
                ring.style.strokeDashoffset = offset;
            }
        });
        if (updateBarRing) {
            lastBarSecond = remaining;
        }
        if (timer.classList.contains("done") !== isDone) {
            timer.classList.toggle("done", isDone);
        }
        const sheet = document.querySelector(".rest-sheet");
        if (sheet && sheet.classList.contains("done") !== isDone) {
            sheet.classList.toggle("done", isDone);
        }

        if (isDone && !state.beeped) {
            state.beeped = true;
            write(REST_KEY, state);
            beep();
            flash();
            const live = document.getElementById("rest-live");
            if (live) {
                live.textContent = t("Rest over");
            }
        }

        return { leftMs, end: state.end };
    }

    const groupCardOf = (el) => el?.closest(".session-card") || el?.closest(".exercise");
    const exercisesIn = (groupCard) => !groupCard ? []
        : groupCard.classList.contains("superset-card")
            ? Array.from(groupCard.querySelectorAll(":scope > .ex-open > .exercise"))
            : [groupCard];

    function slotStats(exercise) {
        const rows = workingRows(exercise);
        const done = rows.filter(logged).length;
        return { logged: done, planned: rows.length, rest: Number(exercise.dataset.rest) || 0 };
    }

    function restSecondsFor(exercise, groupCard) {
        if (!exercise) return 120;
        const members = exercisesIn(groupCard);
        if (members.length < 2) return Number(exercise.dataset.rest) || 0;
        const idx = members.indexOf(exercise);
        return restAfterWorkingSet(members.map(slotStats), idx);
    }

    function nextRowInGroup(groupCard) {
        const members = exercisesIn(groupCard);
        if (members.length < 2) {
            return groupCard.querySelector(".rows.working form[data-log-set]:not(.pending)");
        }
        const slots = members.map((ex) => {
            const rows = workingRows(ex);
            const next = ex.querySelector(".rows.working form[data-log-set]:not(.pending)");
            return { logged: rows.filter(logged).length, planned: next ? rows.length : rows.filter(logged).length, row: next };
        });
        const idx = nextWorkingIndex(slots);
        return idx >= 0 ? slots[idx].row : null;
    }

    // The next working set not logged yet: in the exercise (or superset, alternating round-robin) just logged,
    // else the first card after it with one left, wrapping round to the top.
    function nextRow() {
        const state = read(REST_KEY, null);
        const anchor = lastExerciseId || (state && state.exercise) || null;
        const cards = Array.from(document.querySelectorAll(".session-card"));
        const from = anchor ? cards.findIndex((c) => exercisesIn(c).some((ex) => ex.id === anchor)) : -1;
        const order = from < 0 ? cards : cards.slice(from).concat(cards.slice(0, from));
        for (const card of order) {
            const row = nextRowInGroup(card);
            if (row) {
                return row;
            }
        }
        return null;
    }

    // What comes after the rest: the next set (above), with its suggested weight and reps. Returns the sentence the rest
    // sheet shows, which the alert on a locked phone says too; empty when every planned set is logged.
    function showNext() {
        const next = nextRow();
        const card = next && next.closest(".exercise");
        const name = card ? card.dataset.name : "";
        const kg = next ? next.querySelector('input[name="weightKg"]') : null;
        const reps = next ? next.querySelector('input[name="reps"]') : null;
        const kgValue = kg && (kg.value || kg.dataset.suggested);
        const left = reps && (reps.value || reps.dataset.suggested);
        const right = next?.querySelector('input[name="repsRight"]');
        const other = right && (right.value || (!reps.value && right.dataset.carriedRight));
        const repsValue = left && other && other !== left ? left + "/" + other : left;
        const unit = card?.dataset.unit || ""; // " s" in a timed exercise
        const bare = unit && Number(String(kgValue).replace(",", ".")) === 0; // a hold without weight
        const shortSet = bare ? repsValue + unit : `${kgValue} × ${repsValue}${unit}`;
        // The bar is short: the set's number while it stays in the same exercise, else the exercise's name (SPEC 7).
        const short = document.querySelector("[data-rest-next-short]");
        if (short) {
            const state = read(REST_KEY, null);
            const working = next ? Array.from(next.parentElement.children) : [];
            const what = !card ? "" : state && state.exercise === card.id ? t("Set {0}", working.indexOf(next) + 1) : name;
            short.textContent = !what ? t("Rest") : kgValue && repsValue ? `${what} · ${shortSet}` : what;
        }
        const sentence = !name ? "" : kgValue && repsValue
            ? t("Next: {0}", name) + " · " + (bare ? shortSet : t("{0} kg × {1}", kgValue, repsValue + unit))
            : t("Next: {0}", name);
        const long = document.querySelector("[data-rest-next]");
        if (long) {
            long.textContent = sentence;
        }
        return sentence;
    }

    function adjustRest(byMs) {
        const state = read(REST_KEY, null);
        if (!state) {
            return;
        }
        state.end = Math.max(Date.now(), state.end) + byMs;
        state.total = Math.max(state.total, Math.ceil((state.end - Date.now()) / 1000));
        state.beeped = false;
        write(REST_KEY, state);
        ensureTicking();
        alertAtEnd();
    }

    document.addEventListener("click", (event) => {
        if (event.target.closest("#rest-add, [data-rest-add]")) {
            unlockAudio();
            adjustRest(30000);
        } else if (event.target.closest("#rest-skip, [data-rest-skip]")) {
            clearRest();
        }
    });

    // ---- holding a timed set (SPEC 7) ----
    // Counts into the next set's seconds from the time it was started, so a locked phone doesn't lose any. It beeps at
    // the suggested time and goes on. The ✓ stops it too; the set is logged only by the ✓.

    let hold = null; // { row, input, button, start, goal, timer }

    function endHold() {
        clearInterval(hold.timer);
        hold.button.classList.remove("is-holding");
        hold.button.querySelector("[data-hold-label]").textContent = t("Start timer");
        hold = null;
    }

    const heldSeconds = () => Math.max(1, Math.floor((Date.now() - hold.start) / 1000));

    function tickHold() {
        if (!hold.row.isConnected || hold.row.matches(".pending")) {
            endHold();
            return;
        }
        const seconds = heldSeconds();
        hold.input.value = seconds;
        if (hold.goal && seconds >= hold.goal) {
            hold.goal = 0;
            beep();
        }
    }

    function stopHold() {
        const { row, input } = hold;
        input.value = heldSeconds();
        endHold();
        if (row.parentElement) saveDrafts(row.parentElement);
    }

    function startHold(button) {
        const row = button.closest(".exercise").querySelector(".rows.working form[data-log-set]:not(.pending)");
        if (!row) return;
        const input = row.querySelector('input[name="reps"]');
        unlockAudio();
        keepAwake();
        clearRest(); // the next set has begun
        hold = { row, input, button, start: Date.now(), goal: Number(input.dataset.suggested) || 0, timer: setInterval(tickHold, 250) };
        button.classList.add("is-holding");
        button.querySelector("[data-hold-label]").textContent = t("Stop");
        tickHold();
    }

    document.addEventListener("click", (event) => {
        const button = event.target.closest("[data-hold-timer]");
        if (!button) return;
        const same = hold?.button === button;
        if (hold) stopHold();
        if (!same) startHold(button);
    });

    // ---- one exercise open at a time, progress and the next set (SPEC 7) ----
    // In an active session the cards fold to one line, apart from the one being worked on. A card's rows stay in the
    // page while it is folded (the queue and the drafts find them there); only how it shows changes.

    const CHECK = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M5.5 12.5l4.25 4.25L18.5 7.5"/></svg>';
    const logged = (row) => row.matches(".done, .pending");
    const workingRows = (card) => Array.from(card.querySelectorAll(".rows.working > .set-row"));

    function openCard(card) {
        if (!card || !card.classList.contains("is-foldable")) return;
        document.querySelectorAll(".session-card.is-foldable:not(.is-folded)").forEach((other) => {
            if (other !== card && !holdsOpen(other)) {
                other.classList.add("is-folded");
                other.querySelector(":scope > .ex-fold")?.setAttribute("aria-expanded", "false");
            }
        });
        card.classList.remove("is-folded");
        card.querySelector(":scope > .ex-fold")?.setAttribute("aria-expanded", "true");
    }

    // A card with a change that isn't saved, or a set the server refused, stays open so it can be dealt with.
    const holdsOpen = (card) => !!card.querySelector(".set-row:is(.is-dirty, .is-unsaved, .is-saving)")
        || Array.from(card.querySelectorAll("form[data-log-set]:not(.pending) input:is([name=weightKg], [name=reps], [name=repsRight])")).some((input) => input.value !== "");

    // Once the last planned set of a card (or every exercise in a superset) is logged, it folds and the next card opens.
    function advanceFrom(card) {
        if (!card.classList.contains("is-foldable") || workingRows(card).some((row) => !logged(row))) return;
        setTimeout(() => {
            if (!card.isConnected || holdsOpen(card)) return;
            const cards = Array.from(document.querySelectorAll(".session-card.is-foldable"));
            const from = cards.indexOf(card);
            const next = cards.slice(from + 1).concat(cards.slice(0, from))
                .find((c) => workingRows(c).some((row) => !logged(row)));
            card.classList.add("is-folded");
            card.querySelector(":scope > .ex-fold")?.setAttribute("aria-expanded", "false");
            if (next) {
                openCard(next);
                const still = matchMedia("(prefers-reduced-motion: reduce)").matches;
                next.scrollIntoView({ behavior: still ? "auto" : "smooth", block: "start" });
            }
        }, 450);
    }

    document.addEventListener("click", (event) => {
        const toggle = event.target.closest("[data-ex-toggle]");
        if (toggle) openCard(groupCardOf(toggle));
    });

    // The folded line and badge of each card (or superset), the header's sets logged of planned, and the set marked next.
    function refreshSession() {
        if (!sessionActive) return;
        let done = 0;
        let planned = 0;
        document.querySelectorAll(".session-card.is-foldable").forEach((card) => {
            const working = workingRows(card);
            const isSuperset = card.classList.contains("superset-card");
            // A card left with warm-ups only (its exercise swapped after a warm-up) shows those.
            const warmupOnly = working.length === 0;
            const rows = warmupOnly ? Array.from(card.querySelectorAll(".rows.warmups > .set-row")) : working;
            const sets = rows.filter(logged).map((row) => {
                const left = row.querySelector('input[name="reps"]').value;
                const right = row.querySelector('input[name="repsRight"]')?.value;
                return [row.querySelector('input[name="weightKg"]').value, right && right !== left ? left + "/" + right : left];
            });
            if (!warmupOnly) {
                done += sets.length;
                planned += rows.length;
            }
            const complete = rows.length > 0 && sets.length === rows.length;
            card.classList.toggle("is-started", sets.length > 0 && !complete);
            card.classList.toggle("is-complete", complete);
            const badge = card.querySelector(":scope > .ex-fold [data-ex-badge]");
            if (badge) {
                badge.innerHTML = complete ? CHECK : `${sets.length}/${rows.length}`;
                badge.style.setProperty("--done", rows.length ? String(sets.length / rows.length) : "0");
            }
            const summary = card.querySelector(":scope > .ex-fold [data-ex-summary]");
            if (summary) {
                if (sets.length === 0) {
                    summary.textContent = card.dataset.plannedText;
                } else if (isSuperset) {
                    const count = complete ? (rows.length === 1 ? t("1 set") : t("{0} sets", rows.length)) : t("{0} of {1} sets", sets.length, rows.length);
                    summary.textContent = t("{0} · {1}", t("Superset"), count);
                } else {
                    const same = sets.every((s) => s[0] === sets[0]?.[0]);
                    const unit = card.dataset.unit || "";
                    const amounts = sets.map((s) => s[1]).join(", ") + unit;
                    const values = same && unit && Number(sets[0][0]) === 0 ? amounts
                        : same ? t("{0} kg × {1}", sets[0][0], amounts)
                        : sets.map((s) => `${s[0]} × ${s[1]}${unit}`).join(", ");
                    const count = warmupOnly ? t("Warm-up")
                        : complete ? (rows.length === 1 ? t("1 set") : t("{0} sets", rows.length)) : t("{0} of {1} sets", sets.length, rows.length);
                    summary.textContent = count + " · " + values;
                }
            }
        });
        const progress = document.querySelector("[data-sets-progress]");
        if (progress) progress.textContent = t("{0} of {1} sets", done, planned);
        const bar = document.querySelector("[data-sets-bar]");
        if (bar) bar.style.width = planned ? `${Math.round((done / planned) * 100)}%` : "0";
        document.querySelectorAll(".set-row.is-next").forEach((row) => row.classList.remove("is-next"));
        nextRow()?.classList.add("is-next");
    }

    // The workout's running time in the header, from its start, as the server first wrote it.
    let clockTimer = null;
    function tickClock() {
        const stats = document.querySelector("[data-session-stats]");
        const label = stats && stats.querySelector("[data-elapsed]");
        if (!label) return;
        const total = Math.max(0, Math.floor((Date.now() - Number(stats.dataset.started)) / 1000));
        const pad = (n) => String(n).padStart(2, "0");
        const text = total >= 3600 ? `${Math.floor(total / 3600)}:${pad(Math.floor(total / 60) % 60)}:${pad(total % 60)}` : `${Math.floor(total / 60)}:${pad(total % 60)}`;
        label.textContent = t("In progress · {0}", text);
    }

    // ---- screen wake lock: keep the phone awake between sets during a workout (iOS 18.4+) ----

    let wakeLock = null;

    async function keepAwake() {
        if (!sessionActive || !("wakeLock" in navigator) || (wakeLock && !wakeLock.released)) {
            return;
        }
        try {
            wakeLock = await navigator.wakeLock.request("screen");
        } catch {
            wakeLock = null;
        }
    }

    // ---- pocket lock: with the wake lock on, a phone in a pocket stays lit and gets taps ----
    // A black layer takes every tap until one finger holds still on it for a second. app.css fills the ring meanwhile.

    const UNLOCK_MS = 1000;
    const UNLOCK_MOVE_PX = 24;
    let unlocking = null; // { x, y, timer } of the finger holding

    const pocketLock = () => document.getElementById("pocket-lock");

    function cancelUnlock() {
        if (unlocking) {
            clearTimeout(unlocking.timer);
            unlocking = null;
            pocketLock()?.classList.remove("is-holding");
        }
    }

    function unlockScreen() {
        cancelUnlock();
        const lock = pocketLock();
        if (lock) {
            lock.hidden = true;
        }
        document.querySelector("[data-pocket-lock]")?.focus({ preventScroll: true });
    }

    document.addEventListener("click", (event) => {
        if (event.target.closest("[data-pocket-lock]") && pocketLock()) {
            unlockAudio();
            keepAwake();
            pocketLock().hidden = false;
            pocketLock().focus({ preventScroll: true });
        } else if (event.detail === 0 && event.target.closest("#pocket-lock")) {
            unlockScreen(); // the keyboard or a screen reader, neither of which a pocket presses
        }
    });
    document.addEventListener("pointerdown", (event) => {
        if (!event.target.closest("#pocket-lock")) {
            return;
        }
        if (unlocking) {
            cancelUnlock(); // a second finger is a pocket
            return;
        }
        unlocking = { x: event.clientX, y: event.clientY, timer: setTimeout(unlockScreen, UNLOCK_MS) };
        pocketLock().classList.add("is-holding");
    });
    document.addEventListener("pointermove", (event) => {
        if (unlocking && Math.hypot(event.clientX - unlocking.x, event.clientY - unlocking.y) > UNLOCK_MOVE_PX) {
            cancelUnlock();
        }
    });
    ["pointerup", "pointercancel"].forEach((type) => document.addEventListener(type, cancelUnlock));
    document.addEventListener("contextmenu", (event) => {
        if (event.target.closest("#pocket-lock")) {
            event.preventDefault();
        }
    });
    document.addEventListener("keydown", (event) => {
        if (event.key === "Tab" && pocketLock()?.hidden === false) {
            event.preventDefault();
        }
    });

    // ---- start ----

    if (navigator.storage && navigator.storage.persist) {
        navigator.storage.persist().catch(() => {});
    }

    flush();

    // The session page: merge pending sets into it, keep the phone awake and run the rest timer.
    // Leaving the page (soft navigation) stops the timer loops and releases the wake lock.
    window.gymModule("session", (el) => {
        sessionId = Number(el.dataset.sessionId);
        sessionActive = el.dataset.active === "true";
        restAlerts = el.dataset.restAlerts === "true";
        restorePending();
        restoreDrafts();
        document.querySelectorAll(".rows.working").forEach(renumber);
        watchRows();
        refreshSession();
        if (sessionActive) {
            tickClock();
            clockTimer = setInterval(tickClock, 1000);
        }
        flush();
        keepAwake();
        ensureTicking();
        alertAtEnd();
        return () => {
            if (hold) endHold();
            cancelUnlock();
            clearInterval(clockTimer);
            clockTimer = null;
            if (rowsObserver) {
                rowsObserver.disconnect();
                rowsObserver = null;
            }
            sessionId = null;
            sessionActive = false;
            restAlerts = false;
            lastExerciseId = null;
            stopTicking();
            if (wakeLock) {
                wakeLock.release().catch(() => {});
                wakeLock = null;
            }
        };
    });
})();
