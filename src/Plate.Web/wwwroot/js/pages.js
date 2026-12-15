// Per-page setup that survives soft navigation. A page marks an element with data-module="name"; the module's
// init runs once per element and may return a cleanup that runs before the content is swapped out.
// Loaded without defer, so page scripts at the end of <body> can register before the deferred scripts run.
(function () {
    "use strict";

    // Bars fill on a page's first sight in a session (app.css .is-first-sight). On a full load the class has to be
    // there before the first paint, or full bars would show and then start over; motion.js, which is deferred,
    // records the sight and takes the class from here.
    try {
        const seen = (window.sessionStorage.getItem("gym.seen") || "").split("|");
        if (!window.matchMedia("(prefers-reduced-motion: reduce)").matches && !seen.includes("reveal:" + location.pathname)) {
            document.documentElement.classList.add("is-first-sight");
        }
    } catch {
        // No storage: motion.js decides.
    }

    const modules = new Map();
    let cleanups = [];

    function mount(scope) {
        scope.querySelectorAll("[data-module]").forEach((el) => {
            const init = modules.get(el.dataset.module);
            if (!init || el.gymMounted) {
                return;
            }
            el.gymMounted = true;
            const cleanup = init(el);
            if (typeof cleanup === "function") {
                cleanups.push(cleanup);
            }
        });
    }

    window.gymModule = (name, init) => {
        modules.set(name, init);
        mount(document);
    };

    document.addEventListener("gym:beforeswap", () => {
        cleanups.forEach((c) => {
            try {
                c();
            } catch (e) {
                console.error(e);
            }
        });
        cleanups = [];
    });
    document.addEventListener("gym:page", () => mount(document));
    document.addEventListener("DOMContentLoaded", () => mount(document));

    // Runs fn(el) once el is on screen: at once if any of it shows already (or it has no box to wait for), otherwise
    // when its top comes within 96 % of the viewport height. Also reveals elements that were jumped past in a single
    // fast scroll step so nothing can stay stuck at opacity: 0. Waits end when the page is swapped.
    let seenObserver = null;
    const waiting = new Map();
    const fireSeen = (el) => {
        if (seenObserver) {
            seenObserver.unobserve(el);
        }
        const callbacks = waiting.get(el) || [];
        waiting.delete(el);
        if (waiting.size === 0) {
            window.removeEventListener("scroll", sweepSeen, true);
        }
        callbacks.forEach((callback) => {
            try {
                callback(el);
            } catch (e) {
                console.error(e); // one failing callback must not strand the rest of the batch
            }
        });
    };
    const sweepSeen = () => {
        const cutoff = window.innerHeight * 0.96;
        for (const el of Array.from(waiting.keys())) {
            const box = el.getBoundingClientRect();
            if ((box.width === 0 && box.height === 0) || box.top <= cutoff) {
                fireSeen(el);
            }
        }
    };
    window.gymWhenSeen = (el, fn) => {
        const box = el.getBoundingClientRect();
        if (!("IntersectionObserver" in window) || (box.width === 0 && box.height === 0) || box.top <= window.innerHeight * 0.96) {
            fn(el);
            return;
        }
        if (!seenObserver) {
            seenObserver = new IntersectionObserver((entries) => {
                entries.forEach((entry) => {
                    if (!entry.isIntersecting && entry.boundingClientRect.top > window.innerHeight * 0.96) {
                        return;
                    }
                    fireSeen(entry.target);
                });
            }, { rootMargin: "0px 0px -4% 0px" });
        }
        if (!waiting.has(el)) {
            if (waiting.size === 0) {
                window.addEventListener("scroll", sweepSeen, { passive: true, capture: true });
            }
            waiting.set(el, []);
            seenObserver.observe(el);
        }
        waiting.get(el).push(fn);
    };
    document.addEventListener("gym:beforeswap", () => {
        if (seenObserver) {
            seenObserver.disconnect();
        }
        waiting.clear();
        window.removeEventListener("scroll", sweepSeen, true);
    });
})();
