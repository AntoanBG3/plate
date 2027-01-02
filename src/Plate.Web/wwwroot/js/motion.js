// Motion and small interactions shared by every page: tap feedback, page transition direction, the large title
// collapsing into the top bar, numbers, rings and lines that animate the first time they are on screen, rows that animate in and out,
// bottom sheets, context menus and swipe to delete. Only transform and opacity are animated on lists.
(function () {
    "use strict";

    const root = document.documentElement;
    const reduce = window.matchMedia("(prefers-reduced-motion: reduce)");
    const $$ = (sel, el = document) => Array.from(el.querySelectorAll(sel));
    const snappy = () => getComputedStyle(root).getPropertyValue("--ease-snappy").trim() || "ease-out";
    const gentle = () => getComputedStyle(root).getPropertyValue("--ease-gentle").trim() || "ease-out";
    // A duration token from tokens.css in milliseconds, so a timer here can't drift from the CSS it waits for.
    const tokenMs = (name, fallback) => {
        const value = getComputedStyle(root).getPropertyValue(name).trim();
        const n = parseFloat(value);
        return Number.isFinite(n) ? Math.round(n * (/\d\s*s$/.test(value) && !value.endsWith("ms") ? 1000 : 1)) : fallback;
    };

    function store(kind, key, value) {
        try {
            if (value === undefined) {
                return window[kind].getItem(key);
            }
            window[kind].setItem(key, value);
        } catch {
            return null;
        }
        return null;
    }

    // ---- tap feedback (iOS only applies :active with a touch listener, so drive a class) ----

    const pressable = ".btn, .tap, .tab, .icon-btn, .info-btn, .done-btn, .segment, .mode-tab, .rest-btn, .topbar-back, .topbar-action, .ex-actions button, .ex-name-btn, .row-link";
    document.addEventListener("pointerdown", (event) => {
        const el = event.target.closest(pressable);
        if (!el || el.disabled) {
            return;
        }
        el.classList.add("is-pressed");
        const release = () => {
            el.classList.remove("is-pressed");
            window.removeEventListener("pointerup", release);
            window.removeEventListener("pointercancel", release);
            window.removeEventListener("scroll", release, true);
        };
        window.addEventListener("pointerup", release);
        window.addEventListener("pointercancel", release);
        window.addEventListener("scroll", release, true);
    }, { passive: true });

    // ---- page transitions: tabs slide sideways in tab-bar order, deeper pages push, shallower pages pop ----

    function remember() {
        store("sessionStorage", "gym.nav", JSON.stringify({ depth: root.dataset.depth, tab: root.dataset.tab, page: root.dataset.page }));
    }
    window.addEventListener("pageswap", remember);
    window.addEventListener("pagehide", remember);
    window.addEventListener("pagereveal", (event) => {
        if (!event.viewTransition) {
            return;
        }
        let from = null;
        try {
            from = JSON.parse(store("sessionStorage", "gym.nav") || "null");
        } catch {
            from = null;
        }
        const to = { depth: Number(root.dataset.depth || 0), tab: root.dataset.tab };
        let nav = "tab";
        if (from && from.page && from.page === root.dataset.page) {
            // The same page at another address (the Barcode tab back with wrong digits): it changes in place.
            nav = "swap";
        } else if (window.matchMedia("(min-width: 1024px)").matches) {
            nav = "tab"; // on a wide screen every page fades in (nav.js)
        } else if (from && from.tab === to.tab && Number(from.depth) !== to.depth) {
            nav = to.depth > Number(from.depth) ? "forward" : "back";
        } else if (from && from.tab !== to.tab) {
            const tabs = Array.from(document.querySelectorAll(".tabbar .tab"), (t) => t.getAttribute("href"));
            const a = tabs.indexOf("/" + from.tab);
            const b = tabs.indexOf("/" + to.tab);
            if (a >= 0 && b >= 0) {
                nav = b > a ? "next" : "prev";
            }
        }
        root.dataset.nav = reduce.matches ? "tab" : nav;
        // The page that was left couldn't name its parts for this change, so nothing is matched across the load.
        root.classList.add("is-full-load");
        event.viewTransition.ready.catch(() => {});
        event.viewTransition.finished.catch(() => {}).finally(() => {
            delete root.dataset.nav;
            root.classList.remove("is-full-load");
        });
    });

    // ---- large title collapses into the compact bar ----

    let titleObserver = null;
    function bindLargeTitle() {
        if (titleObserver) {
            titleObserver.disconnect();
            titleObserver = null;
        }
        const bar = document.querySelector("[data-topbar]");
        // In the admin area the title of what is open: the list's own is hidden on a phone.
        const title = document.querySelector(".admin-opened .large-title") || document.querySelector(".large-title");
        if (!bar) {
            return;
        }
        bar.classList.remove("is-compact", "is-covering", "always-title");
        if (title && "IntersectionObserver" in window) {
            // The bar gets its background as soon as the top of the page goes under it, or the two are drawn over each
            // other, and its title once the large one is gone.
            const head = title.closest(".page-head, .fd-head") || title;
            titleObserver = new IntersectionObserver((entries) => {
                for (const entry of entries) {
                    if (entry.target === title) bar.classList.toggle("is-compact", !entry.isIntersecting);
                    if (entry.target === head) bar.classList.toggle("is-covering", entry.intersectionRatio < 0.99);
                }
            }, { rootMargin: `-${bar.offsetHeight}px 0px 0px 0px`, threshold: [0, 0.99] });
            titleObserver.observe(title);
            if (head !== title) titleObserver.observe(head);
        } else if (!title) {
            bar.classList.add("is-compact", "always-title");
        }
    }
    bindLargeTitle();

    // ---- numbers count up and rings draw in, the first time they are seen this session ----

    function seenBefore(key) {
        const seen = store("sessionStorage", "gym.seen") || "";
        if (seen.split("|").includes(key)) {
            return true;
        }
        store("sessionStorage", "gym.seen", seen + "|" + key);
        return false;
    }

    function countTo(el, to, ms) {
        const from = Number(el.dataset.from || 0);
        const decimals = (String(el.dataset.count).split(".")[1] || "").length;
        const fmt = (v) => v.toFixed(decimals);
        if (!ms) {
            el.textContent = fmt(to);
            return;
        }
        const start = performance.now();
        const step = (now) => {
            const p = Math.min(1, (now - start) / ms);
            el.textContent = fmt(from + (to - from) * (1 - Math.pow(1 - p, 4)));
            if (p < 1) {
                requestAnimationFrame(step);
            }
        };
        requestAnimationFrame(step);
    }

    // First sight of a page this session, with motion allowed.
    function firstSight() {
        return !reduce.matches && !seenBefore("reveal:" + location.pathname);
    }

    // Each animation starts once its element is on screen (pages.js gymWhenSeen). Until then the element shows where
    // its animation starts (a count at data-from, a ring or line undrawn), so it never jumps back from its final value.
    function reveal(scope, animate) {
        $$("[data-count]", scope).forEach((el) => {
            if (!animate) {
                return;
            }
            el.dataset.from = el.dataset.from || "0";
            countTo(el, Number(el.dataset.from), 0);
            window.gymWhenSeen(el, () => countTo(el, Number(el.dataset.count), 700));
        });
        $$("[data-progress]", scope).forEach((el) => {
            const value = Math.max(0, Math.min(1, Number(el.dataset.progress)));
            const len = el.getTotalLength();
            const end = len * (1 - value);
            el.style.strokeDasharray = `${len} ${len}`;
            if (value === 0) {
                el.style.opacity = "0";
            }
            if (!animate || value === 0) {
                el.style.strokeDashoffset = `${end}`;
                return;
            }
            el.style.strokeDashoffset = `${len}`;
            window.gymWhenSeen(el, () => {
                el.style.strokeDashoffset = `${end}`;
                el.animate([{ strokeDashoffset: len }, { strokeDashoffset: end }],
                    { duration: 800, delay: 60, easing: "cubic-bezier(.2,.8,.2,1)", fill: "backwards" });
            });
        });
        $$("[data-draw]", scope).forEach((el) => {
            if (!animate) {
                return;
            }
            const len = el.getTotalLength();
            el.style.strokeDasharray = `${len} ${len}`;
            el.style.strokeDashoffset = `${len}`;
            window.gymWhenSeen(el, () => {
                el.style.strokeDashoffset = "0";
                el.animate([{ strokeDashoffset: len }, { strokeDashoffset: 0 }],
                    { duration: 700, delay: 100, easing: "cubic-bezier(.3,.7,.2,1)", fill: "backwards" });
            });
        });
    }

    // Blocks that start below the fold rise in as they come into view, on a page's first sight only (apple.com's
    // StaggeredFadeIn, smaller and quicker for a tool used every day). The class is only ever added here, so the page
    // shows in full if this script fails.
    function riseBelowFold(main) {
        // Blocks that come into view in the same frame rise one after another; the count restarts with the next frame.
        let risen = 0;
        // The sections in .columns are blocks of their own.
        main.querySelectorAll(":scope > :not(.columns), .columns > *").forEach((block) => {
            if (block.getBoundingClientRect().top < window.innerHeight) {
                return;
            }
            block.classList.add("is-pending-rise");
            window.gymWhenSeen(block, (el) => {
                if (risen === 0) {
                    queueMicrotask(() => { risen = 0; });
                }
                el.style.setProperty("--rise-delay", `${risen++ * 60}ms`);
                el.classList.replace("is-pending-rise", "is-rising");
                const done = (event) => {
                    if (event.target !== el) {
                        return;
                    }
                    el.removeEventListener("animationend", done);
                    el.classList.remove("is-rising");
                    el.style.removeProperty("--rise-delay");
                };
                el.addEventListener("animationend", done);
            });
        });
    }

    // Bars (.meter, app.css) fill only while the page has this class: on its first sight, not on every return. On a
    // full load pages.js has already set it, before the first paint. It comes off once the bars are full, so a bar
    // swapped in later doesn't fill again.
    let firstSightTimer = null;
    function markFirstSight(first) {
        clearTimeout(firstSightTimer);
        root.classList.toggle("is-first-sight", first);
        if (first) {
            firstSightTimer = setTimeout(() => root.classList.remove("is-first-sight"), 1000);
        }
    }

    const firstLoad = firstSight();
    reveal(document, firstLoad);
    markFirstSight(firstLoad);
    if (firstLoad && document.getElementById("main")) {
        riseBelowFold(document.getElementById("main"));
    }

    // After a soft navigation (nav.js) the new page needs its own title binding and first-sight animations. The page
    // transition is the entrance; the blocks inside a page that slides or fades in don't move as well.
    document.addEventListener("gym:page", () => {
        bindLargeTitle();
        const main = document.getElementById("main");
        const first = firstSight();
        reveal(main, first);
        markFirstSight(first);
        if (first) {
            riseBelowFold(main);
        }
    });

    // ---- things that appear or leave: htmx rows, list items ----

    // Longer moves take longer, as apple.com's expanding trays do (there clamp(h × 2/3, 400, 800) ms), at this app's
    // tempo: a single row about 240 ms, a tall block up to 480 ms.
    function motionDuration(height) {
        return Math.round(Math.min(480, Math.max(240, 200 + height / 2)));
    }

    function appear(el) {
        if (reduce.matches || !(el instanceof HTMLElement)) {
            return;
        }
        const h = el.offsetHeight;
        el.animate([{ height: "0px", opacity: 0, overflow: "hidden" }, { height: `${h}px`, opacity: 1, overflow: "hidden" }],
            { duration: motionDuration(h), easing: snappy() });
    }

    // A collapse runs inside htmx's swap delay; longer than that and the row is replaced before it has finished.
    function collapse(el, maxMs = Infinity) {
        if (reduce.matches || !(el instanceof HTMLElement)) {
            return Promise.resolve();
        }
        const h = el.offsetHeight;
        const duration = Math.min(maxMs, Math.round(motionDuration(h) * 0.75));
        if (duration <= 0) {
            return Promise.resolve();
        }
        return el.animate([{ height: `${h}px`, opacity: 1, overflow: "hidden" }, { height: "0px", opacity: 0, overflow: "hidden" }],
            { duration, easing: "cubic-bezier(.4,0,.2,1)", fill: "forwards" }).finished;
    }

    // The delay in an hx-swap such as "outerHTML swap:180ms" or "swap:0.2s" (inherited like htmx does), or 0 when the
    // swap is immediate.
    function swapDelay(el) {
        const holder = el && el.closest("[hx-swap]");
        const match = /swap:(\d*\.?\d+)(ms|s)\b/.exec((holder && holder.getAttribute("hx-swap")) || "");
        return match ? Math.round(Number(match[1]) * (match[2] === "s" ? 1000 : 1)) : 0;
    }

    document.addEventListener("htmx:afterSwap", (event) => {
        const swap = event.detail.requestConfig && event.detail.requestConfig.elt && event.detail.requestConfig.elt.getAttribute("hx-swap");
        if (swap && swap.startsWith("beforeend")) {
            const target = event.detail.target;
            appear(target.lastElementChild);
        }
    });

    // Rows deleted through htmx collapse during the swap delay (the set rows use hx-swap="outerHTML swap:180ms").
    document.addEventListener("htmx:beforeSwap", (event) => {
        if (event.detail.xhr.status === 200 && event.detail.serverResponse.trim() === "" && event.detail.target.matches(".set-row, .row, li")) {
            // htmx dispatches this on the swap target; the element that made the request (and holds hx-swap) is in the detail.
            collapse(event.detail.target, swapDelay(event.detail.requestConfig && event.detail.requestConfig.elt));
        }
    });

    // On iOS the keyboard needs focus inside the tap. Keep this field outside the part
    // being replaced, then hand focus and any early typing to the matching control.
    function startInput(opener, parent = document.body) {
        const kind = opener.dataset.focus;
        const input = document.createElement(kind === "textarea" ? "textarea" : "input");
        if (kind !== "textarea") input.type = kind === "search" ? "search" : "text";
        if (kind === "search") input.enterKeyHint = "search";
        if (kind === "decimal") input.inputMode = "decimal";
        input.autocomplete = "off";
        input.className = "input pending-input";
        input.placeholder = opener.textContent.trim();
        input.setAttribute("aria-label", input.placeholder);
        parent.append(input);
        const remove = () => input.remove();
        input.addEventListener("blur", remove, { once: true });
        input.focus({ preventScroll: true });

        function finish(scope) {
            const field = scope.querySelector("[autofocus]");
            if (!field || field.type !== input.type || field.inputMode !== input.inputMode) {
                remove();
                return false;
            }
            const active = document.activeElement === input;
            if (active) field.focus({ preventScroll: true });
            if (input.value) {
                field.value = field.maxLength < 0 ? input.value : input.value.slice(0, field.maxLength);
                if (active) field.setSelectionRange(input.selectionStart, input.selectionEnd);
                field.dispatchEvent(new Event("input", { bubbles: true }));
            } else if (active && field.value) {
                field.select();
            }
            remove();
            return active;
        }
        return { finish, remove };
    }
    window.gymStartInput = startInput;

    // ---- bottom sheets: gentle spring up, page behind scales down, drag down to dismiss ----

    let openSheet = null;
    let lastFocus = null;
    let sheetFromKeyboard = false;
    const backgroundSheets = [];

    function controls(sheet) {
        return Array.from(sheet.querySelectorAll("button, a[href], input, select, textarea, [tabindex]"))
            .filter(el => el.tabIndex >= 0 && !el.matches(":disabled") && el.getClientRects().length > 0);
    }

    function focusSheet(sheet, last = false, preferField = false, containerOnly = false) {
        const list = controls(sheet);
        const panel = sheet.querySelector(".sheet-panel");
        panel.tabIndex = -1;
        const field = preferField ? list.find(el => el.hasAttribute("autofocus")) : null;
        (field || (containerOnly ? panel : list[last ? list.length - 1 : 0]) || panel).focus({ preventScroll: true });
    }

    function showSheet(sheet, opener = document.activeElement, { keyboard = false } = {}) {
        if (!sheet) {
            return;
        }
        if (openSheet === sheet) return;
        const trigger = opener?.closest?.(".menu")?.parentElement.querySelector("[data-menu-trigger]") || opener;
        closeMenus();
        if (openSheet) {
            backgroundSheets.push({ sheet: openSheet, opener: lastFocus, keyboard: sheetFromKeyboard });
            openSheet.inert = true;
        } else {
            document.body.style.setProperty("--sheet-origin-y", `${Math.round(window.scrollY)}px`);
        }
        lastFocus = trigger;
        sheetFromKeyboard = keyboard;
        sheet.inert = false;
        sheet.hidden = false;
        sheet.getBoundingClientRect();
        document.body.classList.add("sheet-open");
        openSheet = sheet;
        const panel = sheet.querySelector(".sheet-panel");
        panel.style.transform = "";
        focusSheet(sheet, false, true, !keyboard);
        sheet.dispatchEvent(new CustomEvent("sheet:open"));
    }

    function hideSheet(expected = openSheet, { restoreFocus = sheetFromKeyboard } = {}) {
        const sheet = openSheet;
        if (!sheet || !expected) return;
        if (expected !== sheet) {
            const index = backgroundSheets.findIndex(entry => entry.sheet === expected);
            if (index < 0) return;
            const [removed] = backgroundSheets.splice(index, 1);
            const child = backgroundSheets[index];
            if (child && expected.contains(child.opener)) child.opener = removed.opener;
            if (!child && expected.contains(lastFocus)) lastFocus = removed.opener;
            expected.hidden = true;
            expected.dispatchEvent(new CustomEvent("sheet:close"));
            return;
        }
        const opener = lastFocus;
        const previous = backgroundSheets.pop();
        openSheet = previous?.sheet || null;
        lastFocus = previous?.opener || null;
        sheetFromKeyboard = previous?.keyboard || false;
        sheet.inert = true;
        if (openSheet) openSheet.inert = false;
        document.body.classList.toggle("sheet-open", !!openSheet);
        sheet.querySelector(".sheet-panel").style.transform = "";
        sheet.dispatchEvent(new CustomEvent("sheet:close"));
        const done = () => {
            if (openSheet !== sheet && !backgroundSheets.some(entry => entry.sheet === sheet)) {
                sheet.hidden = true;
            }
            if (!openSheet) {
                document.body.style.removeProperty("--sheet-origin-y");
            }
        };
        reduce.matches ? done() : setTimeout(done, tokenMs("--dur-sheet-out", 260));
        if (restoreFocus && opener?.isConnected) {
            opener.focus({ preventScroll: true });
        } else if (!openSheet) {
            document.getElementById("main")?.focus({ preventScroll: true });
        }
        if (openSheet && !openSheet.contains(document.activeElement)) {
            focusSheet(openSheet, false, false, !restoreFocus);
        }
    }
    window.gymSheet = { show: showSheet, hide: hideSheet };

    document.addEventListener("click", (event) => {
        const opener = event.target.closest("[data-sheet-open]");
        if (opener) {
            event.preventDefault();
            closeMenus();
            // A choice in a sheet marked data-sheet-replace (the Food day's add sheet) takes that sheet's place instead of
            // stacking on it, so closing the new one goes back to the page and focus to what opened the first.
            const replaced = opener.closest(".sheet[data-sheet-replace]");
            const trigger = replaced && replaced === openSheet ? lastFocus || opener
                : opener.closest(".menu")?.parentElement.querySelector("[data-menu-trigger]") || opener;
            const keyboard = event.detail === 0;
            if (replaced) hideSheet(replaced, { restoreFocus: false });
            const sheet = document.getElementById(opener.dataset.sheetOpen);
            showSheet(sheet, trigger, { keyboard });
            const body = sheet?.querySelector("[data-remote-sheet]");
            if (body && opener.dataset.focus) body.gymTyping = startInput(opener, body.parentElement);
            return;
        }
        if (event.target.closest("[data-sheet-close]") || event.target.classList.contains("sheet-scrim")) {
            hideSheet(openSheet, { restoreFocus: event.detail === 0 });
        }
    });
    document.addEventListener("focusin", event => {
        if (openSheet && !openSheet.contains(event.target)) focusSheet(openSheet);
    });
    function clearTyping(body) {
        body.gymTyping?.remove();
        delete body.gymTyping;
    }
    document.addEventListener("sheet:close", event => {
        const body = event.target.querySelector("[data-remote-sheet]");
        if (body) clearTyping(body);
    }, true);
    document.addEventListener("htmx:beforeRequest", event => {
        const body = event.detail.target;
        if (!body?.matches("[data-remote-sheet]")) return;
        const template = document.getElementById("remote-sheet-status");
        if (!template) return;
        body.replaceChildren(template.content.cloneNode(true));
        const title = body.closest(".sheet-panel")?.getAttribute("aria-labelledby");
        if (title) body.querySelector("[data-sheet-load-status]").id = title;
    });
    for (const name of ["htmx:responseError", "htmx:sendError", "htmx:timeout"]) {
        document.addEventListener(name, event => {
            const status = event.detail.target?.querySelector("[data-sheet-load-status]");
            if (status) {
                status.textContent = t("Couldn't load the page.");
                clearTyping(event.detail.target);
            }
        });
    }
    document.addEventListener("htmx:afterSwap", event => {
        const body = event.detail.target;
        if (body.gymTyping) {
            const typing = body.gymTyping;
            delete body.gymTyping;
            if (openSheet?.contains(body) && typing.finish(body)) return;
        }
        if (openSheet && openSheet.contains(body) &&
            (!openSheet.contains(document.activeElement) || document.activeElement.matches(".sheet-panel"))) {
            focusSheet(openSheet, false, true, !sheetFromKeyboard);
        }
    });
    document.addEventListener("gym:beforeswap", () => {
        while (openSheet) hideSheet(openSheet, { restoreFocus: false });
        closeInfo();
    });
    document.addEventListener("keydown", (event) => {
        if (openSheet && event.key === "Tab") {
            const list = controls(openSheet);
            const edge = event.shiftKey ? list[0] : list.at(-1);
            if (list.length === 0 || edge === document.activeElement || !list.includes(document.activeElement)) {
                event.preventDefault();
                focusSheet(openSheet, event.shiftKey);
            }
        }
        if (event.key === "Escape") {
            hideSheet(openSheet, { restoreFocus: true });
            closeMenus();
            closeInfo();
        }
    });

    let drag = null;
    document.addEventListener("pointerdown", (event) => {
        const handle = event.target.closest(".sheet-grabber, .sheet-head, .sheet-drag");
        const panel = handle && handle.closest(".sheet-panel");
        if (!panel || event.target.closest("button, a, input")) {
            return;
        }
        drag = { panel, y: event.clientY, t: performance.now(), dy: 0, v: 0 };
        panel.style.transition = "none";
        panel.setPointerCapture(event.pointerId);
    });
    document.addEventListener("pointermove", (event) => {
        if (!drag) {
            return;
        }
        const now = performance.now();
        const dy = event.clientY - drag.y;
        drag.v = (dy - drag.dy) / Math.max(1, now - drag.t);
        drag.t = now;
        drag.dy = dy;
        const y = dy < 0 ? -Math.sqrt(-dy) * 2 : dy;
        drag.panel.style.transform = `translateY(${y}px)`;
        document.body.style.setProperty("--sheet-progress", String(1 - Math.max(0, Math.min(1, dy / drag.panel.offsetHeight))));
    });
    document.addEventListener("pointerup", () => {
        if (!drag) {
            return;
        }
        const { panel, dy, v } = drag;
        drag = null;
        panel.style.transition = "";
        document.body.style.removeProperty("--sheet-progress");
        if (dy > panel.offsetHeight * 0.25 || v > 0.6) {
            panel.style.transform = "translateY(100%)";
            hideSheet(openSheet, { restoreFocus: false });
        } else {
            panel.style.transform = "";
        }
    });

    window.addEventListener("pointercancel", () => {
        if (!drag) return;
        drag.panel.style.transition = "";
        drag.panel.style.transform = "";
        document.body.style.removeProperty("--sheet-progress");
        drag = null;
    });

    // ---- context menus ----

    function closeMenus(except) {
        $$(".menu.is-open").forEach((menu) => {
            if (menu !== except) {
                menu.classList.remove("is-open");
                const trigger = menu.parentElement.querySelector("[data-menu-trigger]");
                if (trigger) {
                    trigger.setAttribute("aria-expanded", "false");
                    // A closed menu can't hold focus (it becomes visibility: hidden), so focus goes back to its button.
                    if (menu.contains(document.activeElement)) {
                        trigger.focus({ preventScroll: true });
                    }
                }
            }
        });
    }
    // Under its button, above it when that is where it fits, and otherwise as low as the bars at the bottom allow.
    function placeMenu(menu) {
        const gap = 4, edge = 8;
        const at = menu.parentElement.getBoundingClientRect();
        // The tab bar (a side bar on a wide screen) and the rest timer over it.
        const bars = $$(".tabbar, #rest-timer:not([hidden])").map((bar) => bar.getBoundingClientRect()).filter((r) => r.width > r.height);
        const floor = Math.min(window.innerHeight, ...bars.map((r) => r.top)) - edge;
        const ceiling = (document.querySelector("[data-topbar]")?.getBoundingClientRect().bottom || 0) + edge;
        const height = menu.offsetHeight;
        let top = at.bottom + gap;
        if (top + height > floor && !menu.closest("[data-topbar]")) {
            const above = at.top - gap - height;
            top = above >= ceiling ? above : Math.max(ceiling, floor - height);
        }
        menu.style.top = `${Math.round(top - at.top)}px`;
        menu.style.transformOrigin = `right ${Math.round((at.top + at.bottom) / 2 - top)}px`;
    }
    document.addEventListener("click", (event) => {
        const trigger = event.target.closest("[data-menu-trigger]");
        if (trigger) {
            closeInfo();
            const menu = trigger.parentElement.querySelector(".menu");
            closeMenus(menu);
            const open = menu.classList.toggle("is-open");
            if (open) placeMenu(menu);
            trigger.setAttribute("aria-expanded", String(open));
            if (open) {
                const first = menu.querySelector("button, a");
                if (first && event.detail === 0) {
                    first.focus();
                }
            }
            return;
        }
        if (!event.target.closest(".menu")) {
            closeMenus();
        }
    });

    // ---- info popovers (?) ----

    function closeInfo(except) {
        $$(".info-popover.is-open").forEach((pop) => {
            if (pop !== except) {
                pop.classList.remove("is-open");
                const trigger = pop.parentElement.querySelector("[data-info-trigger]");
                if (trigger) {
                    trigger.setAttribute("aria-expanded", "false");
                    if (pop.contains(document.activeElement)) {
                        trigger.focus({ preventScroll: true });
                    }
                }
            }
        });
    }

    function positionInfo(trigger, pop) {
        const gutter = 16;
        const tr = trigger.getBoundingClientRect();
        const width = pop.offsetWidth;
        const height = pop.offsetHeight;
        // Centre under the trigger, clamped inside the viewport gutters and beside the navigation of a wide screen; flip
        // above near the bottom bar.
        const main = trigger.closest("main");
        const left = Math.max(gutter + (main ? Math.max(0, main.getBoundingClientRect().left) : 0), Math.min(window.innerWidth - gutter - width, tr.left + tr.width / 2 - width / 2));
        const below = window.innerHeight - 64 - tr.bottom;
        const above = tr.top - 56;
        const top = below < height + 8 && above > below
            ? Math.max(56, tr.top - height - 6)
            : Math.min(window.innerHeight - gutter - height, tr.bottom + 6);
        pop.style.left = `${Math.round(left)}px`;
        pop.style.top = `${Math.round(top)}px`;
    }

    document.addEventListener("click", (event) => {
        const trigger = event.target.closest("[data-info-trigger]");
        if (trigger) {
            event.preventDefault();
            event.stopPropagation();
            closeMenus();
            const pop = trigger.parentElement.querySelector(".info-popover");
            if (!pop) return;
            closeInfo(pop);
            const willOpen = !pop.classList.contains("is-open");
            pop.classList.toggle("is-open", willOpen);
            trigger.setAttribute("aria-expanded", String(willOpen));
            if (willOpen) {
                positionInfo(trigger, pop);
            }
            return;
        }
        const open = event.target.closest(".info-popover");
        if (!open) {
            closeInfo();
        } else if (open.closest("label") && !event.target.closest("a")) {
            event.preventDefault(); // a tap on the explanation would work the label's switch
        }
    });
    window.addEventListener("resize", () => closeInfo(), { passive: true });
    window.addEventListener("scroll", (event) => {
        if (!event.target?.closest?.(".info-popover")) {
            closeInfo();
        }
    }, { capture: true, passive: true });

    // ---- swipe a set or food row left to reveal its actions (Delete / Remove, and Move on food); vertical drags still scroll ----

    function swipeWidth(row) {
        const tray = row.querySelector(":scope > .swipe-actions, :scope > .set-delete, :scope > .set-delete-form");
        return tray?.offsetWidth || 88;
    }

    function closeSwipes(except = null) {
        $$(".set-row.is-open, [data-swipe-row].is-open").forEach((row) => {
            if (row === except) return;
            row.classList.remove("is-open");
            const content = row.querySelector(".set-content, .swipe-content");
            if (content) {
                content.style.transform = "";
            }
        });
    }
    window.gymCloseSwipes = closeSwipes;

    let swipe = null;
    let suppressClick = null;
    document.addEventListener("click", (event) => {
        if (suppressClick && event.target.closest("[data-swipe-row]") === suppressClick && event.target.closest("[data-swipe-row] > .swipe-content")) {
            suppressClick = null;
            event.preventDefault();
            event.stopImmediatePropagation();
            return;
        }
        const content = event.target.closest("[data-swipe-row].is-open > .swipe-content");
        if (content) {
            event.preventDefault();
            event.stopImmediatePropagation();
            closeSwipes();
        }
    }, true);
    document.addEventListener("pointerdown", (event) => {
        if (event.button > 0 || event.isPrimary === false) {
            return;
        }
        // A swipe may start on a field: the fields fill most of the row, and a touch that moves sideways doesn't focus one.
        const content = event.target.closest(".set-row:not(.pending) > .set-content, [data-swipe-row] > .swipe-content");
        if (!content || !content.parentElement.querySelector(":scope > .swipe-actions, :scope > .set-delete, :scope > .set-delete-form") || event.target.closest("button")) {
            return;
        }
        const row = content.parentElement;
        swipe = { content, row, width: swipeWidth(row), wasOpen: row.classList.contains("is-open"), x: event.clientX, y: event.clientY, dx: 0, active: false };
    });
    document.addEventListener("pointermove", (event) => {
        if (!swipe) {
            return;
        }
        const dx = event.clientX - swipe.x;
        const dy = event.clientY - swipe.y;
        if (!swipe.active) {
            if (Math.abs(dy) > 8) {
                swipe = null;
                return;
            }
            if (Math.abs(dx) < 8) {
                return;
            }
            if (!swipe.wasOpen && dx > 0) {
                return;
            }
            swipe.active = true;
            closeSwipes(swipe.row);
            swipe.row.classList.add("is-swiping");
            swipe.content.style.transition = "none";
            // A mouse press focuses the field it started on; a swipe isn't meant to edit it.
            if (swipe.row.contains(document.activeElement)) {
                document.activeElement.blur();
            }
        }
        const base = swipe.wasOpen ? -swipe.width : 0;
        swipe.dx = Math.min(0, Math.max(-(swipe.width + 32), base + dx));
        swipe.content.style.transform = `translateX(${swipe.dx}px)`;
    });
    window.addEventListener("pointerup", () => {
        if (!swipe) {
            return;
        }
        if (swipe.active) {
            // The swipe ended on a link (a food row): it isn't a tap, so the click that follows must not open it.
            const swiped = swipe.row;
            suppressClick = swiped;
            setTimeout(() => { if (suppressClick === swiped) suppressClick = null; }, 400);
            const open = swipe.wasOpen ? swipe.dx < -(swipe.width - 44) : swipe.dx < -44;
            swipe.content.style.transition = "";
            swipe.row.classList.remove("is-swiping");
            swipe.row.classList.toggle("is-open", open);
            swipe.content.style.transform = open ? `translateX(-${swipe.width}px)` : "";
        }
        swipe = null;
    });
    window.addEventListener("pointercancel", () => {
        if (!swipe) return;
        swipe.content.style.transition = "";
        swipe.content.style.transform = swipe.row.classList.contains("is-open") ? `translateX(-${swipe.width}px)` : "";
        swipe.row.classList.remove("is-swiping");
        swipe = null;
    });
    document.addEventListener("click", (event) => {
        if (!event.target.closest(".set-row.is-open, [data-swipe-row].is-open")) {
            closeSwipes();
        }
    });

    // ---- instant filter for long lists (exercise picker) ----

    // Two words match when one is the start of the other as typed so far ("abd" for "abduction"), or when they are
    // forms of the same word: a shared start of at least four letters, or all of a three-letter item word, with at
    // most three letters differing at the end of each ("curls" and "curl", "abductor" and "abduction", "клекове" and
    // "клек", "rows" and "row"). Two-letter item words ("up" in "Push-up") only match as typed so far or as a plural
    // ("ups"), so "upright" doesn't find every push-up.
    function sameWord(typed, word) {
        let common = 0;
        while (common < typed.length && common < word.length && typed[common] === word[common]) {
            common++;
        }
        if (common === typed.length || typed === word + "s" || typed === word + "es") {
            return true;
        }
        return word.length >= 3 && common >= Math.min(4, word.length)
            && typed.length - common <= 3 && word.length - common <= 3;
    }

    // An item matches when it contains the query as text, with or without spaces and hyphens ("pull down" finds "Lat
    // pulldown"), or when every word of the query matches one of its words, in any order ("row cable", "cable flies").
    function filterMatches(query, text) {
        const q = query.trim().toLocaleLowerCase();
        const item = text.toLocaleLowerCase();
        if (!q || item.includes(q)) {
            return true;
        }
        const joined = (s) => s.replace(/[^\p{L}\p{N}]+/gu, "");
        if (joined(q) && joined(item).includes(joined(q))) {
            return true;
        }
        // "flies" is read as "fly" ("flyes" already matches it).
        const words = (s) => s.split(/[^\p{L}\p{N}]+/u).filter(Boolean)
            .map((w) => (w.length > 4 && w.endsWith("ies") ? w.slice(0, -3) + "y" : w));
        const typed = words(q);
        const itemWords = words(item);
        return typed.length > 0 && typed.every((w) => itemWords.some((word) => sameWord(w, word)));
    }

    // The search field and the choices beside it name the same list: data-filter="#list" for the text, and
    // data-filter-by="muscle" on a select whose value an item must have as its data-muscle. An empty choice is "all".
    document.addEventListener("input", (event) => {
        const changed = event.target.closest("[data-filter]");
        if (!changed) {
            return;
        }
        const controls = $$("[data-filter]").filter((el) => el.dataset.filter === changed.dataset.filter);
        const choices = controls.filter((el) => el.dataset.filterBy && el.value);
        const scope = document.querySelector(changed.dataset.filter);
        const q = controls.find((el) => !el.dataset.filterBy)?.value ?? "";
        let any = false;
        $$("[data-filter-group]", scope).forEach((group) => {
            let shown = 0;
            $$("[data-filter-item]", group).forEach((item) => {
                const match = choices.every((el) => item.dataset[el.dataset.filterBy] === el.value) && filterMatches(q, item.dataset.filterItem);
                item.hidden = !match;
                shown += match ? 1 : 0;
            });
            group.hidden = shown === 0;
            any = any || shown > 0;
        });
        const empty = scope.querySelector("[data-filter-empty]");
        if (empty) {
            empty.hidden = any;
        }
    });

    // ---- faded edges on scroll areas: an edge fades only while there is more past it ----

    function updateFade(el) {
        const x = el.classList.contains("scroll-fade-x");
        const position = x ? el.scrollLeft : el.scrollTop;
        const max = x ? el.scrollWidth - el.clientWidth : el.scrollHeight - el.clientHeight;
        el.style.setProperty("--fade-start", position > 1 ? "transparent" : "#000");
        el.style.setProperty("--fade-end", position < max - 1 ? "transparent" : "#000");
    }

    // Size changes cover a sheet opening (its list goes from no box to a box); content swaps are handled below.
    const fadeResize = "ResizeObserver" in window ? new ResizeObserver((entries) => entries.forEach((entry) => updateFade(entry.target))) : null;
    function bindFades(scope) {
        $$(".scroll-fade", scope).forEach((el) => {
            if (!el.gymFade) {
                el.gymFade = true;
                el.addEventListener("scroll", () => updateFade(el), { passive: true });
            }
            if (fadeResize) {
                fadeResize.observe(el);
            }
            updateFade(el);
        });
    }
    bindFades(document);
    document.addEventListener("gym:beforeswap", () => fadeResize && fadeResize.disconnect());
    document.addEventListener("gym:page", () => bindFades(document));
    document.addEventListener("htmx:afterSwap", (event) => {
        const el = event.detail.target.closest(".scroll-fade");
        if (el) {
            updateFade(el);
        }
    });

    // ---- toast ----
    // A toast with an action (Undo) belongs to the page it was shown on and goes away on another one. Its timer pauses
    // while it is pressed. The action is posted through nav.js, which shows the page again (keeping the scroll
    // position); when it fails, a new toast says so and offers to try again.

    const toastEl = document.getElementById("toast");
    let toastTimer;
    let toastMs = 0;
    let lastToast = null;

    function hideToast(animate) {
        clearTimeout(toastTimer);
        if (!toastEl || toastEl.hidden) {
            return;
        }
        const done = () => {
            if (toastEl.dataset.path) {
                // Remembered so a tap meant for it, landing just after it went, doesn't reach what was under it.
                lastToast = { at: performance.now(), rect: toastEl.getBoundingClientRect() };
            }
            toastEl.hidden = true;
            delete toastEl.dataset.path;
        };
        if (!animate || reduce.matches) {
            done();
            return;
        }
        toastEl.animate([{ opacity: 1 }, { opacity: 0, transform: "translateY(12px)" }], { duration: 160, easing: "ease-in" })
            .finished.then(done, () => {}); // cancelled by the next toast, which is showing now
    }

    function armToast() {
        clearTimeout(toastTimer);
        toastTimer = setTimeout(() => hideToast(true), toastMs);
    }

    if (toastEl) {
        toastEl.addEventListener("pointerdown", () => clearTimeout(toastTimer));
        for (const name of ["pointerup", "pointercancel", "pointerleave"]) {
            toastEl.addEventListener(name, () => {
                if (!toastEl.hidden) {
                    armToast();
                }
            });
        }
    }

    document.addEventListener("click", (event) => {
        const r = lastToast && lastToast.rect;
        // A tap on the toast showing now, in the place of the one that went, is meant for it.
        if (r && !toastEl.contains(event.target) && performance.now() - lastToast.at < 400
            && event.clientX >= r.left && event.clientX <= r.right && event.clientY >= r.top && event.clientY <= r.bottom) {
            event.preventDefault();
            event.stopImmediatePropagation();
        }
    }, true);

    function runAction(action, button) {
        button.disabled = true;
        hideToast(false);
        const body = new URLSearchParams({
            __RequestVerificationToken: window.gymToken ? window.gymToken() : "",
            returnUrl: location.pathname + location.search,
        });
        const retry = () => window.gymToast(t("Undo didn't go through."), { label: t("Try again"), url: action.url });
        if (window.gymNav) {
            window.gymNav(action.url, { init: { method: "POST", body }, push: false, keepScroll: true, scrollY: window.scrollY, onPostError: retry, fallback: retry });
            return;
        }
        fetch(action.url, { method: "POST", credentials: "same-origin", body })
            .then((response) => (response.ok ? location.reload() : retry()), retry);
    }

    // An action ({ label, url }) adds a button that posts to url and comes back to this page.
    window.gymToast = function (text, action) {
        if (!toastEl) {
            return;
        }
        const message = document.createElement("span");
        message.textContent = text;
        toastEl.replaceChildren(message);
        if (action) {
            const wrap = document.createElement("div");
            wrap.className = "toast-action";
            const button = document.createElement("button");
            button.type = "button";
            button.textContent = action.label;
            button.addEventListener("click", () => runAction(action, button));
            wrap.appendChild(button);
            toastEl.appendChild(wrap);
            toastEl.dataset.path = location.pathname + location.search;
        } else {
            delete toastEl.dataset.path;
        }
        toastEl.getAnimations().forEach((a) => a.cancel());
        toastEl.hidden = false;
        toastMs = action ? 6000 : 5000;
        armToast();
    };
    window.gymToast.hide = () => hideToast(false);

    // Undo offered by the server: after a redirect (data in #main) or by an htmx response (gym:undo event).
    function offerUndo(scope) {
        const data = scope && scope.querySelector("[data-undo-url]");
        if (data) {
            window.gymToast(data.dataset.undoText, { label: t("Undo"), url: data.dataset.undoUrl });
        }
    }
    offerUndo(document.getElementById("main"));

    // A page that keeps its place, or opens further down, has its message above what is on screen: say it in a toast.
    function repeatMessage(main) {
        const banner = main && main.querySelector(":scope > .banner:is(.is-success, .is-info)");
        if (banner && banner.getBoundingClientRect().bottom <= (document.querySelector("[data-topbar]")?.offsetHeight || 0)
            && !main.querySelector("[data-undo-url]")) {
            window.gymToast(banner.textContent.trim());
        }
    }
    document.addEventListener("gym:page", () => {
        if (toastEl && toastEl.dataset.path && toastEl.dataset.path !== location.pathname + location.search) {
            hideToast(false);
        }
        offerUndo(document.getElementById("main"));
        repeatMessage(document.getElementById("main"));
    });
    document.body.addEventListener("gym:undo", (event) => {
        window.gymToast(t(event.detail.text), { label: t("Undo"), url: event.detail.url });
    });
})();
