// The offline page is served by the service worker: take language and theme from the cookies the app sets,
// make "Try again" reload, and reload by itself once the server answers /health again.
(function () {
    var c = document.cookie;
    var theme = (c.match(/(?:^|; )gym\.theme=(\w+)/) || [])[1];
    if (theme) {
        document.documentElement.setAttribute("data-theme", theme);
    }
    if ((c.match(/(?:^|; )gym\.lang=(\w+)/) || [])[1] === "bg") {
        document.documentElement.lang = "bg";
        document.title = "Няма връзка · Plate";
    }
    var asking = false;
    function ask() {
        if (asking || document.visibilityState === "hidden") {
            return;
        }
        asking = true;
        var controller = new AbortController();
        var timer = setTimeout(function () { controller.abort(); }, 3000);
        fetch("/health", { cache: "no-store", signal: controller.signal })
            .then(function (r) { if (r.ok) location.reload(); }, function () {})
            .finally(function () { clearTimeout(timer); asking = false; });
    }
    setInterval(ask, 3000);
    window.addEventListener("online", ask);
    document.addEventListener("visibilitychange", function () {
        if (document.visibilityState === "visible") {
            ask();
        }
    });
    document.addEventListener("click", function (event) {
        if (event.target.closest("[data-reload]")) {
            location.reload();
        }
    });
})();
