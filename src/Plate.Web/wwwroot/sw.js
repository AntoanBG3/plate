// Caches static files only (SPEC section 8). Pages and data always come from the server;
// when a page can't be fetched, the offline page is shown instead. Static files carry ?v=<hash>,
// so a cached copy of the exact URL is served without revalidating.
const CACHE = "gym-static-v64";
// The pinned libraries under /lib (the barcode reader's 1.1 MB WASM, Chart.js, htmx, fonts) live in a cache of their
// own that survives a CACHE bump, so a deploy doesn't download them again: Safari refetched all of them on every bump
// (P12, docs/perf/2026-11-22-precache-reuse.md). Bump LIB whenever a file under /lib changes; tests/js/sw-lib.test.cjs
// fails until it is bumped.
const LIB = "gym-lib-v1";
const OFFLINE = "/offline.html";
const NAV_TIMEOUT_MS = 12000;
const EDGE_ERRORS = [502, 503, 504, 520, 521, 522, 523, 524, 530];
const PRECACHE = [
    OFFLINE,
    "/manifest.en.webmanifest",
    "/manifest.bg.webmanifest",
    "/icons/icon-192.png",
    "/icons/icon-512.png",
    "/icons/apple-touch-icon.png",
    "/icons/icon-32.png",
    "/css/tokens.css",
    "/css/app.css",
    "/js/i18n.js",
    "/js/pages.js",
    "/js/queue.js",
    "/js/image.js",
    "/js/feedback.js",
    "/js/motion.js",
    "/js/site.js",
    "/js/session.js",
    "/js/passkey.js",
    "/js/nav.js",
    "/js/install.js",
    "/js/offline.js",
    "/js/progress.js",
    "/js/scanner.js",
    "/js/label.js",
    "/js/voice.js",
    "/js/onboarding.js",
    "/lib/barcode-detector/barcode-detector-3.2.2.ponyfill.js",
    "/lib/barcode-detector/zxing_reader.wasm",
    "/lib/htmx/htmx.min.js",
    "/lib/chartjs/chart.umd.min.js",
    "/lib/fonts/fonts.css",
    "/lib/fonts/fira-sans-400-latin.woff2",
    "/lib/fonts/fira-sans-400-cyrillic.woff2",
    "/lib/fonts/fira-sans-500-latin.woff2",
    "/lib/fonts/fira-sans-500-cyrillic.woff2",
    "/lib/fonts/fira-sans-600-latin.woff2",
    "/lib/fonts/fira-sans-600-cyrillic.woff2",
];

function isLib(path) {
    return path.startsWith("/lib/");
}

// The cache a file belongs in.
function cacheFor(path) {
    return caches.open(isLib(path) ? LIB : CACHE);
}

// The library files already in LIB (from an earlier worker) are kept; only missing ones are fetched. Either cache
// failing to fill fails the install, so the old worker stays in charge.
async function precache() {
    const lib = await caches.open(LIB);
    const missing = [];
    for (const path of PRECACHE.filter(isLib)) {
        if (!(await lib.match(path))) missing.push(path);
    }
    await Promise.all([
        caches.open(CACHE).then((cache) => cache.addAll(PRECACHE.filter((path) => !isLib(path)))),
        lib.addAll(missing),
    ]);
}

self.addEventListener("install", (event) => {
    event.waitUntil(precache().then(() => self.skipWaiting()));
});

self.addEventListener("activate", (event) => {
    event.waitUntil(
        caches.keys()
            .then((keys) => Promise.all(keys.filter((k) => k !== CACHE && k !== LIB).map((k) => caches.delete(k))))
            .then(() => self.clients.claim()));
});

function isStatic(url) {
    return url.origin === self.location.origin && /^\/(css|js|lib)\//.test(url.pathname);
}

// Stores a newly fetched version and drops older versions of the same file. A library's precached copy (its URL
// without ?v=) stays: the next worker finds it there and doesn't download the file again.
async function store(request, url, response) {
    const cache = await cacheFor(url.pathname);
    const keys = await cache.keys();
    await Promise.all(keys
        .filter((k) => new URL(k.url).pathname === url.pathname && k.url !== request.url)
        .filter((k) => !(isLib(url.pathname) && new URL(k.url).search === ""))
        .map((k) => cache.delete(k)));
    await cache.put(request, response);
}

async function staticResponse(event, request, url) {
    const cache = await cacheFor(url.pathname);
    // Exact URL first: versioned URLs (?v=hash) never change, so no revalidation is needed.
    const exact = await cache.match(request);
    if (exact) {
        return exact;
    }
    try {
        const response = await fetch(request);
        if (response.ok) {
            // The page gets the response now; storing it finishes in the background.
            event.waitUntil(store(request, url, response.clone()));
        }
        return response;
    } catch {
        // Offline and this version was never fetched: any cached copy of the file beats nothing.
        return (await cache.match(request, { ignoreSearch: true })) || Response.error();
    }
}

function navigateResponse(request) {
    // No answer at all, a hang past 12 s, or the edge's own error while the app restarts:
    // the offline page, which keeps trying.
    return new Promise((resolve, reject) => {
        const timer = setTimeout(() => reject(new Error("timeout")), NAV_TIMEOUT_MS);
        const settle = (fn, value) => {
            clearTimeout(timer);
            fn(value);
        };
        fetch(request).then(
            (r) => {
                if (EDGE_ERRORS.includes(r.status) && !r.headers.has("Server-Timing")) {
                    settle(reject, r);
                } else {
                    settle(resolve, r);
                }
            },
            (err) => settle(reject, err)
        );
    }).catch(() => caches.match(OFFLINE));
}

self.addEventListener("fetch", (event) => {
    const request = event.request;
    if (request.method !== "GET") {
        return;
    }

    const url = new URL(request.url);

    if (isStatic(url)) {
        event.respondWith(staticResponse(event, request, url));
        return;
    }

    // An export can take longer than a page to begin, and the offline page must never be saved as the file.
    if (request.mode === "navigate" && !url.pathname.endsWith("/export")) {
        event.respondWith(navigateResponse(request));
    }
});
