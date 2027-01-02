// Soft navigation: same-origin links and plain POST forms fetch the next page and swap the top bar, main
// content and overlays inside a View Transition, so the tab bar, scripts and the set queue stay alive.
// Anything unexpected falls back to a normal navigation. The four main tabs are kept in memory while the
// app is open (scoped to the signed-in account and shell, dropped on any write) so returning to a tab shows
// it at once while the server's copy loads; a prefetch started on touch is used once, within a few seconds.
(function () {
    "use strict";

    if (!window.fetch || !window.DOMParser || !history.pushState || !window.htmx) {
        return;
    }

    const root = document.documentElement;
    const reduce = window.matchMedia("(prefers-reduced-motion: reduce)");
    // The navigation is on the left (app.css), where a page as wide as the screen has nowhere to slide in from.
    const wide = window.matchMedia("(min-width: 1024px)");
    const PREFETCH_MS = 4000;
    const SLOW_MS = 120;
    let prefetched = null;
    let current = null;
    let navigation = 0;
    const loaded = new Map(Array.from(document.scripts, (s) => s.src && [new URL(s.src).pathname, Promise.resolve()]).filter(Boolean));

    history.scrollRestoration = "manual";

    // This page loaded again in full after a change on it (below): back to where the user was.
    if (history.state?.keepY) {
        window.scrollTo(0, history.state.keepY);
        history.replaceState(Object.assign({}, history.state, { keepY: undefined }), "");
    }

    // Links that show the same page with another choice: a range, a way to add food.
    const PICKERS = ".segmented, .mode-tabs";

    // Thrown when the response can't be swapped into this page: a different shell (signed in or out, another
    // language) or no app shell at all. Loads the final URL normally; never re-sends a form.
    class FullLoad extends Error {
        constructor(url) {
            super("full load");
            this.url = url;
        }
    }

    function eligibleLink(a, event) {
        if (!a || event.defaultPrevented || event.button > 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) {
            return null;
        }
        if (a.target || a.hasAttribute("download")) {
            return null;
        }
        const url = new URL(a.href, location.href);
        if (url.origin !== location.origin || /\.[a-z0-9]+$/i.test(url.pathname)) {
            return null;
        }
        if (url.pathname === location.pathname && url.search === location.search && url.hash) {
            return null;
        }
        return url;
    }

    function request(url, init) {
        return fetch(url, Object.assign({ credentials: "same-origin", headers: { "X-Gym-Nav": "1" } }, init));
    }

    // Asks again when the answer is lost: no network, an edge error while the app restarts (502 to 504), or silence.
    // Only for reads and for food forms, whose requestId makes the server answer a resend with the first result.
    // An unanswered request is not dropped, another is raced beside it: a slow answer still counts.
    const GIVE_UP_MS = 45000;
    const EDGE_ERRORS = [502, 503, 504, 520, 521, 522, 523, 524, 530];
    const HEDGE_MS = [3000, 4000, 6000, 10000];
    // Nothing usable came back in time. Any other failure has an answer behind it, which a full load can show.
    class NoAnswer extends Error {}
    const isEdgeError = (response) => EDGE_ERRORS.includes(response.status) && !response.headers?.has("Server-Timing");

    // Cloudflare Access guards /admin. Once its session has expired it redirects a fetch to its login on another
    // domain, which fails like a lost connection and never recovers. Only a full load can show that login.
    const isAdmin = (url) => url.pathname === "/admin" || url.pathname.startsWith("/admin/");

    function steady(url, init, isCurrent, first) {
        return new Promise((resolve, reject) => {
            const start = performance.now();
            let done = false;
            let n = 0;
            let timer = null;
            let told = false;

            const end = (settle, value) => {
                if (done) return;
                done = true;
                if (timer) {
                    clearTimeout(timer);
                    timer = null;
                }
                window.removeEventListener("online", onOnline);
                settle(value);
            };
            const say = () => {
                if (!told && isCurrent()) {
                    told = true;
                    window.gymToast(init ? t("No connection. Saving as soon as it's back…") : t("No connection. Trying again…"));
                }
            };
            const later = (ms) => {
                if (timer) clearTimeout(timer);
                const left = GIVE_UP_MS - (performance.now() - start);
                if (left <= 0) {
                    end(reject, new NoAnswer());
                    return;
                }
                timer = setTimeout(ask, Math.min(ms, left));
            };
            const onOnline = () => ask();

            function ask() {
                if (done) return;
                if ((!init && !isCurrent()) || performance.now() - start >= GIVE_UP_MS) {
                    end(reject, new NoAnswer());
                    return;
                }
                if (n > 0) say();
                const attempt = n++;
                // A second GET would otherwise wait 20 s for the first (HTTP cache lock).
                const asked = (attempt === 0 && first) || request(url, Object.assign(attempt ? { cache: "no-store" } : {}, init));
                later(HEDGE_MS[Math.min(attempt, HEDGE_MS.length - 1)]);
                asked.then(
                    (response) => {
                        if (done) return;
                        if (isEdgeError(response)) {
                            if (!init && !isCurrent()) {
                                end(reject, new NoAnswer());
                                return;
                            }
                            say();
                            later(Math.min(500 * 2 ** attempt, 3000));
                            return;
                        }
                        end(resolve, response);
                        if (told) {
                            if (isCurrent()) window.gymToast.hide?.();
                            window.dispatchEvent(new Event("gym:reached"));
                        }
                    },
                    () => {
                        if (done) return;
                        if (!init && !isCurrent()) {
                            end(reject, new NoAnswer());
                            return;
                        }
                        say();
                        later(Math.min(500 * 2 ** attempt, 3000));
                    }
                );
            }

            window.addEventListener("online", onOnline);
            ask();
        });
    }

    function takePrefetch(url) {
        const p = prefetched;
        prefetched = null;
        return p && p.url === url.href && performance.now() - p.at < PREFETCH_MS ? p.promise : null;
    }

    function dropPrefetch() {
        if (prefetched) {
            prefetched.abort.abort();
            prefetched = null;
        }
    }

    // The four tab roots as last seen, in memory for this open app only. Shown at once on a tap and always
    // followed by the server's copy. Scoped to the signed-in account and shell, skipped when a response
    // carries one-shot notices, and dropped on any write or auth/shell change.
    const TABS = ["/today", "/train", "/food", "/progress"];
    const KEEP_MS = 10 * 60000;
    const ONE_SHOT = "[data-undo-url], [data-scroll-to], .banner.is-success, .banner.is-error, .banner.is-info";
    const seen = new Map();
    // Last scroll position and unfolded <details> per page, so returning from a deeper page (Back or a save/delete
    // redirect) lands where the user was even when history.back() can't be used.
    const places = new Map();
    let cacheEpoch = 0;

    const foodDay = () => document.querySelector("#main .food-day")?.dataset?.day || "";
    const foodIsToday = () => document.querySelector("#main .food-day")?.dataset?.today === "true";
    const currentScrollY = () => {
        if (document.body?.classList?.contains?.("sheet-open")) {
            const origin = parseFloat(document.body.style?.getPropertyValue?.("--sheet-origin-y"));
            if (Number.isFinite(origin)) return origin;
        }
        return window.scrollY;
    };
    const placeKey = (url) => {
        const params = Array.from(url.searchParams.entries())
            .filter(([, v]) => v !== "")
            .sort(([a, av], [b, bv]) => a.localeCompare(b) || av.localeCompare(bv));
        const qs = params.length ? "?" + new URLSearchParams(params).toString() : "";
        return url.pathname + qs;
    };
    function rememberPlace(url, day, isToday, scrollY, open) {
        const entry = { scrollY, open };
        places.set(placeKey(url), entry);
        if (url.pathname === "/food" && day) {
            places.set(`/food?date=${day}`, entry);
            if (!url.search || isToday) {
                places.set("/food", entry);
            }
        }
    }
    function isSameFoodDay(a, b, day) {
        return a.pathname === "/food" && b.pathname === "/food" && !!day
            && (a.searchParams.get("date") || day) === (b.searchParams.get("date") || day);
    }
    function originState(state) {
        if (!state?.from) return {};
        return { from: state.from, fromDay: state.fromDay, fromScrollY: state.fromScrollY, fromOpen: state.fromOpen };
    }
    // Whether a Back link points to the page just left (so history.back() restores its exact place and filters).
    function sameBackTarget(fromHref, backUrl, fromDay) {
        if (!fromHref) return false;
        let fromUrl;
        try {
            fromUrl = new URL(fromHref);
        } catch {
            return false;
        }
        if (fromUrl.origin !== backUrl.origin || fromUrl.pathname !== backUrl.pathname) {
            return false;
        }
        if (isAdmin(backUrl) || isSameFoodDay(fromUrl, backUrl, fromDay)) {
            return true;
        }
        for (const [k, v] of backUrl.searchParams) {
            if (v && fromUrl.searchParams.get(k) !== v) {
                return false;
            }
        }
        return true;
    }
    // Whether a POST redirect returned to the exact page this subpage was opened from (same query or same food day).
    function sameReturnPage(fromHref, finalUrl, fromDay) {
        if (!fromHref) return false;
        let fromUrl;
        try {
            fromUrl = new URL(fromHref);
        } catch {
            return false;
        }
        if (fromUrl.origin !== finalUrl.origin || fromUrl.pathname !== finalUrl.pathname) {
            return false;
        }
        return fromUrl.search === finalUrl.search || isSameFoodDay(fromUrl, finalUrl, fromDay);
    }

    const isTab = (url) => TABS.includes(url.pathname) && !url.search && !url.hash;
    const isSignedIn = (el) => !!el.dataset.userId && !!el.dataset.shell && !el.dataset.shell.endsWith("-out");
    function forget() {
        cacheEpoch++;
        seen.clear();
    }
    window.gymForgetTabs = forget; // for a write that is neither a form nor htmx: the queue's sets
    const hasOneShot = (doc) => {
        if (doc.querySelector(ONE_SHOT)) {
            return true;
        }
        const saved = doc.querySelector("[data-saved-review]");
        return !!(saved && saved.dataset?.savedReview);
    };
    // A field of the page in use or holding text that isn't saved yet, such as today's weight, which has no draft.
    const isTyping = () => Array.from(document.querySelectorAll("#main input, #main textarea"))
        .some((field) => field === document.activeElement || field.value !== field.defaultValue);
    const plain = (text) => text
        .replace(/"RequestVerificationToken"\s*:\s*"[^"]*"/g, '"RequestVerificationToken":""')
        .replace(/<input\b[^>]*\bname="__RequestVerificationToken"[^>]*>/gi, '<input name="__RequestVerificationToken">')
        .replace(/\bCfDJ8[\w-]+/g, "")
        .replace(/\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b/gi, "")
        .replace(/\bnonce=(?:"[^"]*"|'[^']*')/gi, "nonce=")
        .replace(/\bdata-elapsed=(?:"[^"]*"|'[^']*')/gi, "data-elapsed")
        .replace(/(<[^>]*\bdata-elapsed\b[^>]*>)[^<]*/gi, "$1");

    function readSeen(url, isBack) {
        if (!isSignedIn(root)) {
            forget();
            return null;
        }
        if (!isTab(url)) {
            return null;
        }
        const leaving = isBack
            ? root.dataset.tab !== url.pathname.slice(1) || Number(root.dataset.depth || 0) > 0
            : url.pathname !== location.pathname;
        if (!leaving) {
            return null;
        }
        const kept = seen.get(url.pathname);
        if (!kept) {
            return null;
        }
        if (kept.userId !== root.dataset.userId || kept.shell !== root.dataset.shell || kept.version !== root.dataset.version) {
            forget();
            return null;
        }
        if (!(performance.now() - kept.at < KEEP_MS)) {
            seen.delete(url.pathname);
            return null;
        }
        return kept;
    }

    // Start loading on touch: on iOS the click arrives 100 to 150 ms after the finger goes down.
    document.addEventListener("pointerdown", (event) => {
        const link = event.target.closest("a[href]");
        // Before the passkey (passkey.js) the answer would be the unlock page, shown again after it.
        const wanted = link?.hasAttribute("data-passkey") ? null : eligibleLink(link, event);
        // Opening a report marks it seen, so only a tap may ask for it, not a finger that goes on to scroll.
        const url = wanted && /^\/admin\/feedback\/\d/.test(wanted.pathname) ? null : wanted;
        // An unsaved edit on this page is sent first (go), so a page fetched now could miss it.
        if (url && !(prefetched && prefetched.url === url.href) && !document.querySelector(".is-dirty")) {
            dropPrefetch();
            const abort = new AbortController();
            const promise = request(url, { signal: abort.signal });
            promise.catch(() => {});
            prefetched = { url: url.href, at: performance.now(), promise, abort };
        }
    }, { passive: true });

    // A tap during a page transition is for the new page, which is already in place under the animation (its
    // ::view-transition overlay lets taps through, app.css): finish the animation at once so what is seen matches.
    document.addEventListener("pointerdown", () => {
        if (current) {
            current.skipTransition();
        }
    }, { capture: true, passive: true });

    // The touch became a scroll (iOS cancels the pointer), so the page won't be opened.
    document.addEventListener("pointercancel", dropPrefetch, { passive: true });

    // Any write makes a prefetched or kept tab page stale.
    document.addEventListener("htmx:beforeRequest", (event) => {
        if ((event.detail?.requestConfig?.verb || "get").toLowerCase() !== "get") {
            dropPrefetch();
            forget();
        }
    });
    document.addEventListener("submit", forget, true);
    document.addEventListener("change", forget, true);
    window.addEventListener("pageshow", (event) => {
        if (event.persisted) {
            forget();
        }
    });

    // Position in the tab bar, or -1 on pages without one (signed out).
    function tabIndex(tab) {
        return Array.from(document.querySelectorAll(".tabbar .tab")).findIndex((t) => t.getAttribute("href") === "/" + tab);
    }

    // "forward" and "back" push and pop within a tab. "next" and "prev" slide sideways to a tab further right or
    // left in the tab bar. "swap" is the same page with other contents (`swap`: a chart range, another day, another
    // way to add food, a row deleted), which crossfades in place wherever it is shown. "tab" fades the new page in:
    // always on a wide screen, and on a phone when the direction is unknown.
    function navType(fromTab, fromDepth, toTab, toDepth, isBack, swap) {
        if (reduce.matches) {
            return "tab";
        }
        if (wide.matches) {
            return swap && fromTab === toTab ? "swap" : "tab";
        }
        if (fromTab !== toTab) {
            const from = tabIndex(fromTab);
            const to = tabIndex(toTab);
            return from < 0 || to < 0 ? "tab" : to > from ? "next" : "prev";
        }
        if (swap) {
            return "swap";
        }
        if (fromDepth === toDepth) {
            return "tab";
        }
        return isBack || toDepth < fromDepth ? "back" : "forward";
    }

    function loadScript(src) {
        const path = new URL(src, location.href).pathname;
        if (loaded.has(path)) {
            return loaded.get(path);
        }
        const pending = new Promise((resolve, reject) => {
            const s = document.createElement("script");
            s.src = src;
            s.onload = resolve;
            s.onerror = (error) => {
                loaded.delete(path);
                s.remove();
                reject(error);
            };
            document.head.appendChild(s);
        });
        loaded.set(path, pending);
        return pending;
    }

    function markActiveTab(tab) {
        document.querySelectorAll(".tabbar .tab").forEach((t) => {
            const on = t.getAttribute("href") === "/" + tab;
            t.classList.toggle("is-active", on);
            if (on) {
                t.setAttribute("aria-current", "page");
            } else {
                t.removeAttribute("aria-current");
            }
        });
    }

    // Makes `to` carry exactly the attributes of `from`, except the ones listed in `keep`.
    function copyAttributes(from, to, keep) {
        Array.from(to.attributes).forEach((a) => {
            if (!keep.includes(a.name) && !from.hasAttribute(a.name)) {
                to.removeAttribute(a.name);
            }
        });
        Array.from(from.attributes).forEach((a) => to.setAttribute(a.name, a.value));
    }

    // The server names the element a change was made to (Notices.Focus); bring it into view if it isn't.
    // A fallback focus (data-scroll-fallback) only runs when we didn't keep or restore the page's scroll position.
    function scrollToFocus(keptScroll = false) {
        const marker = document.querySelector("#main [data-scroll-to]");
        if (!marker || (keptScroll && marker.hasAttribute("data-scroll-fallback"))) {
            return;
        }
        const target = document.getElementById(marker.dataset.scrollTo);
        if (!target) {
            return;
        }
        const r = target.getBoundingClientRect();
        if (r.top < 60 || r.top > window.innerHeight - 160) {
            target.scrollIntoView({ block: "start" });
        }
    }
    scrollToFocus();

    // The admin area's list, which scrolls by itself beside the page opened from it: where it was, or at the open row.
    function placeLists(kept) {
        document.querySelectorAll("[data-keep-scroll]").forEach((el) => {
            const row = el.querySelector(".is-open");
            if (kept.has(el.dataset.keepScroll)) {
                el.scrollTop = kept.get(el.dataset.keepScroll);
            }
            const box = el.getBoundingClientRect(), at = row && row.getBoundingClientRect();
            if (row && (at.bottom > box.bottom || at.bottom < box.top)) {
                el.scrollTop += at.top - box.top - el.clientHeight / 3;
            }
        });
    }
    placeLists(new Map());

    // What was unfolded in a list, by id: it comes back folded, and too short for the place the user was at.
    const unfolded = () => Array.from(document.querySelectorAll("details[id][open]"), (el) => el.id);
    const unfold = (ids) => ids.forEach((id) => {
        const el = document.getElementById(id);
        if (el?.tagName === "DETAILS") {
            el.open = true;
        }
    });

    // A form sent back with an error keeps the user's place (keepScroll), which can leave the message above the
    // screen while they look at the Save button, as if nothing happened. Bring the first visible error into view.
    function revealError() {
        const alert = Array.from(document.querySelectorAll("#main [role=alert]")).find((el) => el.getClientRects().length > 0);
        if (!alert) {
            return;
        }
        const r = alert.getBoundingClientRect();
        if (r.top < 60 || r.bottom > window.innerHeight - 60) {
            alert.scrollIntoView({ block: "center" });
        }
    }

    // Scripts marked data-nav-defer load after the swapped page has painted so heavy libraries don't block the swap.
    // Stops if another navigation takes over or an earlier deferred script fails (loadScript cleans up for retry).
    function loadDeferredScripts(sources, isCurrent) {
        if (!sources.length || !isCurrent()) {
            return;
        }
        const run = async () => {
            for (const src of sources) {
                if (!isCurrent()) {
                    return;
                }
                try {
                    await loadScript(src);
                } catch {
                    return;
                }
            }
        };
        if (typeof requestAnimationFrame === "function") {
            requestAnimationFrame(() => setTimeout(run, 0));
        } else {
            setTimeout(run, 0);
        }
    }

    async function swapIn(doc, finalUrl, { push, isBack, scrollY, open = [], keptScroll = false, clearOrigin = false, leaving = null, instant, same, swap, posted, typing, isCurrent }) {
        if (!isCurrent()) {
            return;
        }
        const next = doc.documentElement;
        const nextShell = doc.querySelector(".app-scale");
        const shell = document.querySelector(".app-scale");
        // data-shell is the language and signed-in state: the script strings and the session live outside the swap.
        // data-version changes on deploy: the stylesheets and scripts in <head> are the old ones until a full load.
        if (!nextShell || !shell || next.dataset.shell !== root.dataset.shell || next.dataset.userId !== root.dataset.userId || next.dataset.version !== root.dataset.version) {
            forget();
            places.clear();
            throw new FullLoad(finalUrl);
        }

        // Scripts in the incoming content load once. Ordinary ones load before the swap so modules mount with the
        // content; scripts marked data-nav-defer load after the page is shown so heavy libraries don't block the swap.
        const scripts = Array.from(doc.querySelectorAll(".app-scale script[src], #overlays script[src]"));
        scripts.forEach((s) => s.remove());
        const deferred = [];
        for (const s of scripts) {
            if (!isCurrent()) {
                return;
            }
            const src = s.getAttribute("src");
            if (s.hasAttribute("data-nav-defer")) {
                deferred.push(src);
                continue;
            }
            await loadScript(src);
        }
        if (!isCurrent()) {
            return;
        }

        // The same page shown again after a change on it ("same") isn't arriving anywhere: it crossfades in place.
        const nav = same ? "same" : navType(root.dataset.tab, Number(root.dataset.depth || 0), next.dataset.tab, Number(next.dataset.depth || 0), isBack, swap);
        const keepTabbar = !!shell.querySelector(".tabbar") && !!nextShell.querySelector(".tabbar");

        const apply = () => {
            if (!isCurrent()) {
                return;
            }
            sheetStep = null;
            document.dispatchEvent(new CustomEvent("gym:beforeswap"));
            // A list beside the page it opened (the admin area on a wide screen) scrolls by itself and is on both.
            const lists = new Map(Array.from(document.querySelectorAll("[data-keep-scroll]"), (el) => [el.dataset.keepScroll, el.scrollTop]));
            if (keepTabbar) {
                shell.querySelector(".topbar").replaceWith(nextShell.querySelector(".topbar"));
                shell.querySelector("#main").replaceWith(nextShell.querySelector("#main"));
                markActiveTab(next.dataset.tab);
            } else {
                shell.replaceWith(nextShell);
            }
            document.getElementById("overlays").replaceWith(doc.getElementById("overlays"));
            copyAttributes(next, root, ["data-nav", "class"]);
            copyAttributes(doc.body, document.body, []);
            document.querySelectorAll("head [data-page-head]").forEach((el) => el.remove());
            doc.querySelectorAll("head [data-page-head]").forEach((el) => document.head.appendChild(el));
            document.title = doc.title;
            // "from" is the page before this one in the history, for Back links and save/delete redirects back to it.
            if (push) {
                history.pushState(Object.assign({ gym: true, from: leaving?.href || location.href },
                    leaving ? { fromDay: leaving.day, fromScrollY: leaving.scrollY, fromOpen: leaving.open } : {}), "", finalUrl);
            } else {
                // Gone back to, a page keeps what was remembered, for the next time. Replacing after returning to
                // the page we came from clears "from" so that page doesn't point to itself.
                const keptState = isBack ? history.state : clearOrigin ? {} : originState(history.state);
                history.replaceState(Object.assign({}, keptState, { gym: true }), "", finalUrl);
            }
            unfold(open);
            window.scrollTo(0, scrollY || 0);
            placeLists(lists);
            scrollToFocus(keptScroll);
            if (posted) {
                revealError();
            }
            htmx.process(document.querySelector(".app-scale"));
            htmx.process(document.getElementById("overlays"));
            // A form sent back with an error marks the field to fix with autofocus, which a swap doesn't apply by itself.
            const field = posted && document.querySelector("#main [autofocus]");
            // Beside its list, what a row opened is what comes next, not the list again.
            const opened = document.querySelector(".admin-list")?.checkVisibility() && document.querySelector(".admin-opened[tabindex]");
            const main = document.getElementById("main");
            if (!typing?.finish(main)) (field || opened || main).focus({ preventScroll: true });
            document.dispatchEvent(new CustomEvent("gym:page", { detail: { nav } }));
        };

        if (current) {
            current.skipTransition();
        }
        if (!document.startViewTransition || instant) {
            apply();
            loadDeferredScripts(deferred, isCurrent);
            return;
        }
        root.dataset.nav = nav;
        const transition = document.startViewTransition(apply);
        // A transition is skipped when the page is hidden or the viewport changes mid-way; the page is still swapped.
        transition.ready.catch(() => {});
        current = transition;
        transition.finished.catch(() => {}).finally(() => {
            if (current === transition) {
                current = null;
                delete root.dataset.nav;
            }
        });
        await transition.updateCallbackDone;
        loadDeferredScripts(deferred, isCurrent);
    }

    async function go(url, { push = true, typing = null, scan = false, init = null, isBack = false, scrollY = 0, open = [], instant = false, keepScroll = false, restoreScroll = false, beforePost = null, onPostError = null, fallback = (error) => {
        if (!(error instanceof NoAnswer)) {
            location.href = url.href;
            return;
        }
        // Stay on the page: a full load would put the browser's or the edge's error page in its place.
        window.gymToast(t("Couldn't load the page."));
        markActiveTab(root.dataset.tab);
    } } = {}) {
        const generation = ++navigation;
        const isCurrent = () => generation === navigation;
        // Remember where we were, for Back and for redirects returning here. After Back or Forward the entry is already the page being gone to.
        const leaving = {
            href: location.href,
            day: foodDay(),
            isToday: foodIsToday(),
            sheetOpen: !!document.body?.classList?.contains?.("sheet-open"),
            scrollY: currentScrollY(),
            open: unfolded(),
        };
        const travel = isBack && !push;
        if (!travel) {
            history.replaceState(Object.assign({}, history.state, { gym: true, scrollY: leaving.scrollY, open: leaving.open }), "");
            rememberPlace(new URL(leaving.href), leaving.day, leaving.isToday, leaving.scrollY, leaving.open);
        }
        const slow = setTimeout(() => {
            if (isCurrent()) {
                root.classList.add("is-navigating");
            }
        }, SLOW_MS);
        let shownEarly = false;
        try {
            if (init) {
                dropPrefetch();
                forget();
            }
            // A set edit still being typed is saved first, so the next page (or this one again) shows it.
            if (window.gymFlushEdits) {
                if (document.querySelector(".is-dirty, .is-saving, .is-unsaved")) {
                    forget();
                }
                await window.gymFlushEdits();
            }
            // A submitted write must still run, even if the user chose another page while edits were flushing.
            if (!isCurrent() && !init) {
                return;
            }
            if (beforePost && !await beforePost()) return;
            if (init) {
                forget();
            }
            const epoch = cacheEpoch;
            let early = null;
            let asked = null;
            const kept = !init ? readSeen(url, isBack) : null;
            if (kept) {
                asked = steady(url, null, isCurrent, takePrefetch(url));
                asked.catch(() => {});
                early = kept.text;
                await swapIn(new DOMParser().parseFromString(early, "text/html"), url.href, {
                    push, isBack, scrollY, open, keptScroll: isBack, leaving, instant, same: false, swap: false, posted: false, isCurrent,
                });
                if (!isCurrent()) {
                    return;
                }
                shownEarly = true;
                push = false;
            }
            const first = !init && takePrefetch(url);
            const retry = !isAdmin(url) && (!init || (init.method === "POST" && !!init.body?.get?.("requestId")));
            const response = await (asked || (retry
                ? steady(url, init, isCurrent, first)
                : first || request(url, init)));
            if (init) {
                forget();
            }
            if (!isCurrent()) {
                return;
            }
            const finalUrl = new URL(response.url || url.href, location.href);
            if (!init && response.status === 401) {
                forget();
                throw new FullLoad(finalUrl.href);
            }
            const html = (response.headers.get("Content-Type") || "").includes("text/html");
            if (init?.method === "POST" && !response.redirected && response.status >= 400
                && (!html || response.status === 404 || response.status === 405 || response.status === 429 || response.status >= 500)) {
                if (onPostError) onPostError();
                else if (response.status === 400 && !html) window.gymToast(await response.text() || t("Something went wrong ({0}). Try again.", response.status));
                else window.gymToast(t("Something went wrong ({0}). Try again.", response.status));
                return;
            }
            if (!html || response.status >= 500) {
                if (init) {
                    // The form reached the server and failed there; sending it again could do it twice.
                    window.gymToast(t("Something went wrong ({0}). Try again.", response.status));
                    return;
                }
                throw new Error("not a page");
            }
            const text = await response.text();
            if (!isCurrent()) {
                return;
            }
            const doc = new DOMParser().parseFromString(text, "text/html");
            const next = doc.documentElement;
            const sameShell = !!doc.querySelector(".app-scale")
                && next.dataset.shell === root.dataset.shell
                && next.dataset.userId === root.dataset.userId
                && next.dataset.version === root.dataset.version;
            const redirected = finalUrl.pathname !== url.pathname || finalUrl.search !== url.search;
            if (!sameShell || !isSignedIn(next) || (shownEarly && redirected)) {
                forget();
            }
            if (!init && isTab(finalUrl)) {
                if (response.ok && epoch === cacheEpoch && sameShell && isSignedIn(next) && !hasOneShot(doc)) {
                    seen.set(finalUrl.pathname, {
                        text,
                        at: performance.now(),
                        userId: next.dataset.userId,
                        shell: next.dataset.shell,
                        version: next.dataset.version,
                    });
                } else {
                    seen.delete(finalUrl.pathname);
                }
            }
            if (shownEarly) {
                if (!sameShell) {
                    throw new FullLoad(finalUrl.href);
                }
                if (!redirected) {
                    if (plain(early) === plain(text) || document.querySelector(".is-dirty, .sheet:not([hidden])") ||
                        document.querySelector(".food-day.selecting") || isTyping()) {
                        return;
                    }
                    keepScroll = true;
                    instant = true;
                }
            }
            const posted = init?.method === "POST";
            // The same page: at the same path, or a view that names itself (data-page) because it is shown at several.
            // During popstate (isBack) the browser has already changed location.href to the destination, so comparing
            // finalUrl against location.href would treat every Back navigation as staying on the same page.
            const page = next.dataset.page;
            const samePlace = !isBack && (finalUrl.pathname === location.pathname || (!!page && page === root.dataset.page));
            const currentUrl = new URL(location.href);
            const sameFoodDay = !isBack && isSameFoodDay(currentUrl, finalUrl, foodDay());
            // A form that comes back as the page it was sent from (an error) is that page again: it keeps its
            // address, since the form's own answers a POST only and would break on reload or Back. A POST on today's
            // /food that redirects to /food?date=today is the same page too, so it doesn't push a second entry.
            const stay = posted && samePlace && (finalUrl.pathname !== location.pathname || (sameFoodDay && !currentUrl.search));
            let shown = stay ? currentUrl : finalUrl;
            const fromDepth = Number(root.dataset.depth || 0);
            const toDepth = Number(next.dataset.depth || 0);
            let keptScroll = isBack;
            let clearOrigin = false;
            // A change that comes back to the same page keeps the user's place on it (Phase 11).
            const closeSelection = posted && redirected && sameFoodDay && url.pathname === "/food/entries/batch" &&
                history.state?.foodSelection && document.querySelector(".food-day.selecting");
            if (!closeSelection && keepScroll && (samePlace || shownEarly)) {
                scrollY = leaving.sheetOpen && !document.body?.classList?.contains?.("sheet-open") ? leaving.scrollY : currentScrollY();
                open = unfolded();
                keptScroll = true;
            } else if (closeSelection || (posted && !samePlace && toDepth < fromDepth && sameReturnPage(history.state?.from, finalUrl, history.state?.fromDay))) {
                // Saved or deleted on a subpage and redirected back to the page it was opened from: pop back to that
                // parent history entry and swap in the already-fetched redirect response so Back never lands on a stale
                // copy or the deleted subpage, and the parent keeps its own "from".
                // Selection adds its own Back step. Consume it when a batch action returns to this day.
                const originStateSaved = closeSelection
                    ? { from: currentUrl.href, fromDay: foodDay(), fromScrollY: leaving.scrollY, fromOpen: unfolded() }
                    : history.state;
                const originUrl = new URL(originStateSaved.from);
                if (isSameFoodDay(originUrl, finalUrl, originStateSaved?.fromDay) && !originUrl.search) {
                    shown = originUrl;
                }
                await new Promise((resolve) => {
                    const finish = (state) => {
                        const s = state || {};
                        resolve(swapIn(doc, shown.href, {
                            push: false,
                            isBack: true,
                            scrollY: s.scrollY ?? (originStateSaved.fromScrollY || 0),
                            open: s.open ?? (originStateSaved.fromOpen || []),
                            keptScroll: true,
                            leaving,
                            instant,
                            same: false,
                            swap: false,
                            posted,
                            typing: null,
                            isCurrent,
                        }));
                    };
                    const timer = setTimeout(() => {
                        if (pendingPop?.timer === timer) {
                            pendingPop = null;
                            finish({ scrollY: originStateSaved.fromScrollY || 0, open: originStateSaved.fromOpen || [] });
                        }
                    }, 150);
                    pendingPop = {
                        timer,
                        handle(state) {
                            clearTimeout(timer);
                            pendingPop = null;
                            finish(state);
                        },
                    };
                    history.back();
                });
                return;
            } else if (((posted && toDepth < fromDepth) || restoreScroll) && !samePlace) {
                const saved = places.get(placeKey(finalUrl));
                if (saved) {
                    scrollY = saved.scrollY;
                    open = saved.open;
                    keptScroll = true;
                }
            }
            const samePage = shown.href === location.href;
            const same = shownEarly || (!isBack && shown.pathname === location.pathname && shown.search === location.search);
            const swap = samePlace && !same;
            await swapIn(doc, shown.href, { push: push && !samePage, isBack, scrollY, open, keptScroll, clearOrigin, leaving, instant, same, swap, posted, typing: redirected ? null : typing, isCurrent });
            // Only a tap on the shortcut starts the camera. Reloading or returning to the tab never does.
            if (scan && isCurrent() && !redirected) document.querySelector("[data-start]")?.click();
        } catch (error) {
            if (!isCurrent()) {
                return;
            }
            if (error instanceof FullLoad) {
                forget();
                if (keepScroll && error.url === location.href) {
                    // A new language, say: the same page, whose place is kept in its history entry.
                    history.replaceState(Object.assign({}, history.state, { keepY: window.scrollY }), "");
                    location.reload();
                    return;
                }
                location.href = error.url;
            } else if (shownEarly) {
                window.gymToast?.(t("Couldn't load the page."));
            } else {
                fallback(error);
            }
        } finally {
            typing?.remove();
            clearTimeout(slow);
            if (isCurrent()) {
                root.classList.remove("is-navigating");
            }
        }
    }

    window.gymNav = (href, options) => go(new URL(href, location.href), options);

    document.addEventListener("click", (event) => {
        const a = event.target.closest("a[href]");
        const url = eligibleLink(a, event);
        if (!url) {
            return;
        }
        event.preventDefault();
        // Back to the page before this one: as the phone's own Back, so it keeps its place, unfolded lists and filters.
        const isTopbarBack = !!a.closest(".topbar-back");
        if (isTopbarBack && sameBackTarget(history.state?.from, url, history.state?.fromDay)) {
            history.back();
            return;
        }
        if (a.closest(".tabbar")) {
            markActiveTab(url.pathname.split("/")[1] || "today");
        }
        // Tapping the current Type or Search tab again should keep the draft.
        let typing = null;
        if (a.dataset?.focus) {
            const field = a.matches("[aria-current=page]") && document.querySelector("#main [autofocus]");
            if (field) {
                field.focus();
                return;
            }
            const sheet = a.closest(".sheet");
            if (sheet) window.gymSheet.hide(sheet);
            typing = window.gymStartInput(a);
        }
        // data-replace: a choice on the page (a mode tab), not somewhere to go back to.
        go(url, {
            push: !a.closest("[data-replace]"), keepScroll: !!a.closest(PICKERS), restoreScroll: isTopbarBack,
            typing, scan: a.hasAttribute("data-scan-now"),
        });
    });

    // Plain POST forms (no htmx): submit with fetch, follow the redirect, swap the result. The form's buttons stay
    // disabled until the request ends, so it can't be sent twice.
    document.addEventListener("submit", (event) => {
        const form = event.target;
        if (event.defaultPrevented || !(form instanceof HTMLFormElement) || form.method.toLowerCase() !== "post") {
            return;
        }
        if (form.hasAttribute("hx-post") || form.target || form.enctype === "multipart/form-data") {
            return;
        }
        const action = new URL(form.action, location.href);
        if (action.origin !== location.origin) {
            return;
        }
        event.preventDefault();
        dropPrefetch();
        const body = new URLSearchParams(new FormData(form, event.submitter));
        const buttons = form.querySelectorAll("button[type=submit], button:not([type])");
        buttons.forEach((b) => { b.disabled = true; });
        go(action, {
            init: { method: "POST", body },
            beforePost: form.hasAttribute("data-finish-workout") && window.gymFlushSets ? async () => {
                const sent = await window.gymFlushSets();
                if (!sent) window.gymToast(t("Some sets are still waiting to send. Try finishing again when you have signal."));
                return sent;
            } : null,
            keepScroll: true,
            push: !form.hasAttribute("data-replace"),
            // A form that changes the whole look (the theme) comes back without a page transition.
            instant: form.hasAttribute("data-instant"),
            // No answer: the change may or may not have been saved, so say so instead of sending it again.
            fallback: () => window.gymToast(t("Couldn't load the page. That change may have been saved. Check before trying again.")),
        }).finally(() => {
            // A swapped-out form is gone anyway; one still on screen (an error) must be usable again.
            form.classList.remove("is-busy");
            buttons.forEach((b) => { b.disabled = false; });
            if (form.isConnected) {
                form.dispatchEvent(new CustomEvent("gym:unsent", { bubbles: true }));
            }
        });
    });

    // Give the scanner a Back step before the camera starts, without changing the URL. Cancel
    // and swipe-down consume the same step. Neither way of closing it needs a page reload.
    let sheetStep = null;
    let pendingPop = null;
    window.gymNav.backCloses = (sheet) => {
        if (sheetStep) return;
        sheetStep = { sheet, url: location.href };
        history.pushState({ ...history.state, sheet: sheet.id }, "");
        sheet.addEventListener("sheet:close", () => {
            if (sheetStep?.sheet === sheet) history.back();
        }, { once: true });
    };

    window.addEventListener("popstate", (event) => {
        if (pendingPop) {
            pendingPop.handle(event.state);
            return;
        }
        if (sheetStep && sheetStep.url === location.href) {
            const { sheet } = sheetStep;
            sheetStep = null;
            window.gymSheet.hide(sheet);
            return;
        }
        const selection = document.querySelector(".food-day.selecting");
        if (selection && !event.state?.foodSelection) {
            const sheet = document.getElementById("move-sheet");
            if (sheet && !sheet.hidden) window.gymSheet.hide(sheet);
            selection.dispatchEvent(new Event("selection:close"));
            return;
        }
        const state = event.state || {};
        // After an iOS edge swipe the browser has already animated the page away; a second slide would replay it.
        go(new URL(location.href), { push: false, isBack: true, scrollY: state.scrollY || 0, open: state.open, instant: !!event.hasUAVisualTransition, fallback: () => location.reload() });
    });
})();
