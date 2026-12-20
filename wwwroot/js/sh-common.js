// Small helpers shared by the project pages (new project, editor) and the cover picker.
// Everything that comes from the server is written with textContent, never innerHTML.
(function () {
    "use strict";

    function el(tag, className, text) {
        const node = document.createElement(tag);
        if (className) node.className = className;
        if (text !== undefined && text !== null) node.textContent = text;
        return node;
    }

    function formatSize(bytes) {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1048576) return (bytes / 1024).toFixed(1) + " KB";
        return (bytes / 1048576).toFixed(1) + " MB";
    }

    let toastTimer = null;
    function notify(text, ok) {
        const toast = document.getElementById("sh-toast");
        if (!toast) return;
        toast.textContent = text;
        toast.classList.toggle("is-ok", !!ok);
        toast.hidden = false;
        clearTimeout(toastTimer);
        toastTimer = setTimeout(function () { toast.hidden = true; }, ok ? 2500 : 7000);
    }

    // Calls the server and returns the parsed JSON. Throws an Error whose message is safe to show.
    // A lost session (401) sends the visitor to the login page.
    async function api(url, options) {
        const token = document.querySelector('input[name="__RequestVerificationToken"]');
        const opts = Object.assign({ credentials: "same-origin", cache: "no-store" }, options || {});
        const headers = Object.assign({ "X-Requested-With": "fetch", "Accept": "application/json" }, opts.headers || {});
        if (opts.method && opts.method !== "GET") {
            headers["RequestVerificationToken"] = token ? token.value : "";
        }
        opts.headers = headers;

        const response = await fetch(url, opts);
        if (response.status === 401) {
            window.location.href = document.body.dataset.loginUrl;
            throw new Error("signed out");
        }

        let body = null;
        try { body = await response.json(); } catch (e) { body = null; }

        if (!response.ok) {
            throw new Error((body && body.error) || "The request failed (HTTP " + response.status + ").");
        }
        return body;
    }

    // For catch blocks: shows the problem unless it was already shown or the visitor is leaving.
    function fail(e) {
        if (e && e.message === "signed out") return;
        if (e && e.handled) return;
        notify((e && e.message) || "Something went wrong.");
    }

    window.Sh = { el: el, formatSize: formatSize, notify: notify, api: api, fail: fail };
})();
