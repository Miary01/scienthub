// Collocated with Views/Projects/Editor.cshtml
// LaTeX editor | PDF preview | online folder + project form.
// Everything that comes from the server is written with textContent, never innerHTML.
(function () {
    "use strict";

    const cfg = document.body.dataset;
    const urls = {
        login: cfg.loginUrl, editor: cfg.editorUrl, mine: cfg.mineUrl, source: cfg.sourceUrl,
        files: cfg.filesUrl, asset: cfg.assetUrl, save: cfg.saveUrl, compile: cfg.compileUrl,
        upload: cfg.uploadUrl, cover: cfg.coverUrl, remove: cfg.deleteUrl, publish: cfg.publishUrl
    };

    const $ = function (id) { return document.getElementById(id); };
    const token = document.querySelector('input[name="__RequestVerificationToken"]');

    const texArea = $("tex");
    const nameInput = $("project-name");
    const descInput = $("project-description");
    const topicInput = $("project-topic");
    const saveBtn = $("save-btn");
    const compileBtn = $("compile-btn");
    const publishBtn = $("publish-btn");
    const pubState = $("pub-state");
    const statusEl = $("save-status");
    const frame = $("pdf-frame");
    const pdfEmpty = $("pdf-empty");
    const logBox = $("log-box");
    const logEl = $("log");
    const folderPath = $("folder-path");
    const fileList = $("file-list");
    const uploadLabel = $("upload-label");
    const fileInput = $("file-input");
    const coverInput = $("cover-input");
    const coverPreview = $("cover-preview");
    const switcher = $("project-switch");
    const toast = $("sh-toast");

    const state = {
        id: cfg.id ? Number(cfg.id) : null,
        published: cfg.published === "true",
        picture: cfg.picture || "",
        folder: cfg.folder || "",
        dirty: false
    };

    const TEMPLATE = [
        "\\documentclass[11pt]{article}",
        "\\usepackage[utf8]{inputenc}",
        "\\usepackage[T1]{fontenc}",
        "\\usepackage{amsmath, graphicx}",
        "",
        "\\title{Untitled}",
        "\\author{" + (cfg.username || "").replace(/_/g, "\\_") + "}",
        "\\date{\\today}",
        "",
        "\\begin{document}",
        "\\maketitle",
        "",
        "\\begin{abstract}",
        "A short summary of the work.",
        "\\end{abstract}",
        "",
        "\\section{Introduction}",
        "Start writing here.",
        "",
        "\\end{document}",
        ""
    ].join("\n");

    // ---------- small helpers ----------

    function el(tag, className, text) {
        const node = document.createElement(tag);
        if (className) node.className = className;
        if (text !== undefined && text !== null) node.textContent = text;
        return node;
    }

    let toastTimer = null;
    function notify(text, ok) {
        toast.textContent = text;
        toast.classList.toggle("is-ok", !!ok);
        toast.hidden = false;
        clearTimeout(toastTimer);
        toastTimer = setTimeout(function () { toast.hidden = true; }, ok ? 2500 : 7000);
    }

    function setStatus(text) { statusEl.textContent = text; }

    function formatSize(bytes) {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1048576) return (bytes / 1024).toFixed(1) + " KB";
        return (bytes / 1048576).toFixed(1) + " MB";
    }

    function assetUrl(name) {
        return urls.asset + "/" + state.id + "?name=" + encodeURIComponent(name) + "&t=" + Date.now();
    }

    // Calls the server and returns the parsed JSON. Throws an Error whose message is safe to show.
    async function api(url, options) {
        const opts = Object.assign({ credentials: "same-origin", cache: "no-store" }, options || {});
        const headers = Object.assign({ "X-Requested-With": "fetch", "Accept": "application/json" }, opts.headers || {});
        if (opts.method && opts.method !== "GET") {
            headers["RequestVerificationToken"] = token ? token.value : "";
        }
        opts.headers = headers;

        const response = await fetch(url, opts);
        if (response.status === 401) {
            window.location.href = urls.login;
            throw new Error("signed out");
        }

        let body = null;
        try { body = await response.json(); } catch (e) { body = null; }

        if (!response.ok) {
            throw new Error((body && body.error) || "The request failed (HTTP " + response.status + ").");
        }
        return body;
    }

    function fail(e) {
        if (e && e.message === "signed out") return;
        if (e && e.handled) return;
        notify((e && e.message) || "Something went wrong.");
    }

    // ---------- editor ----------

    let cm = null;
    if (window.CodeMirror) {
        cm = window.CodeMirror.fromTextArea(texArea, {
            mode: "stex",
            theme: "material-darker",
            lineNumbers: true,
            lineWrapping: true,
            indentUnit: 2,
            tabSize: 2
        });
        cm.on("change", markDirty);
    } else {
        texArea.addEventListener("input", markDirty);
    }

    function getSource() { return cm ? cm.getValue() : texArea.value; }
    function setSource(text) {
        if (cm) { cm.setValue(text); cm.clearHistory(); } else { texArea.value = text; }
        state.dirty = false;
        setStatus("");
    }

    function markDirty() {
        state.dirty = true;
        setStatus("unsaved changes");
    }

    [nameInput, descInput, topicInput].forEach(function (input) {
        input.addEventListener("input", markDirty);
    });

    window.addEventListener("beforeunload", function (event) {
        if (state.dirty) {
            event.preventDefault();
            event.returnValue = "";
        }
    });

    document.addEventListener("keydown", function (event) {
        if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "s") {
            event.preventDefault();
            saveClicked();
        }
    });

    // ---------- save ----------

    // Saves the form and the source. The first save creates the project (and its online folder).
    async function save() {
        const name = nameInput.value.trim();
        if (!name) {
            notify("Give your project a name first.");
            nameInput.focus();
            const error = new Error("no name");
            error.handled = true;
            throw error;
        }

        const result = await api(urls.save, {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({
                id: state.id,
                name: name,
                description: descInput.value,
                topic: topicInput.value,
                tex: getSource()
            })
        });

        const wasNew = state.id === null;
        state.id = result.id;
        state.folder = result.folder || state.folder;
        state.dirty = false;
        setStatus("saved " + new Date().toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" }));

        if (wasNew) {
            window.history.replaceState(null, "", urls.editor + "/" + state.id);
            projectReady();
        }
        refreshSwitcher();
        return state.id;
    }

    async function saveClicked() {
        saveBtn.disabled = true;
        try {
            await save();
            notify("Saved.", true);
        } catch (e) {
            fail(e);
        } finally {
            saveBtn.disabled = false;
        }
    }

    // ---------- compile + PDF ----------

    function showPdf(name) {
        frame.src = assetUrl(name);
        frame.hidden = false;
        pdfEmpty.hidden = true;
    }

    async function compile() {
        compileBtn.disabled = true;
        setStatus("compiling\u2026");
        try {
            await save();
            const result = await api(urls.compile + "/" + state.id, { method: "POST" });

            logEl.textContent = result.log || "";
            logBox.hidden = !result.log;
            logBox.open = !result.ok;

            if (result.ok) {
                showPdf("main.pdf");
                loadFiles();
                setStatus("compiled");
                notify("Compiled.", true);
            } else {
                setStatus("compile failed");
                notify("LaTeX reported errors. See the compiler log.");
            }
        } catch (e) {
            setStatus("");
            fail(e);
        } finally {
            compileBtn.disabled = false;
        }
    }

    // ---------- online folder ----------

    let pdfShown = false;

    function extensionOf(name) {
        const dot = name.lastIndexOf(".");
        return dot < 0 ? "" : name.slice(dot + 1).toLowerCase();
    }

    function renderFiles(files) {
        fileList.replaceChildren();
        if (!files.length) {
            fileList.append(el("li", "sh-empty", "The folder is empty."));
            return;
        }

        files.forEach(function (file) {
            const ext = extensionOf(file.name);
            const row = el("li", "ed-file");
            row.append(el("span", "ed-file-icon", ext ? ext.slice(0, 4) : "file"));

            const link = el("a", "ed-file-name", file.name);
            link.href = state.id ? assetUrl(file.name) : "#";
            if (file.name.toLowerCase() === "main.tex") {
                link.removeAttribute("href"); // the editor already shows it
            } else if (ext === "pdf") {
                link.addEventListener("click", function (event) {
                    event.preventDefault();
                    showPdf(file.name);
                });
            } else {
                link.target = "_blank";
                link.rel = "noopener noreferrer";
            }
            row.append(link);

            row.append(el("span", "ed-file-size", formatSize(file.size)));

            if (file.name.toLowerCase() !== "main.tex") {
                const remove = el("button", "ed-file-remove", "\u00D7");
                remove.type = "button";
                remove.title = "Delete " + file.name;
                remove.setAttribute("aria-label", "Delete " + file.name);
                remove.addEventListener("click", function () { removeFile(file.name); });
                row.append(remove);
            }
            fileList.append(row);
        });

        if (!pdfShown && files.some(function (f) { return f.name.toLowerCase() === "main.pdf"; })) {
            pdfShown = true;
            showPdf("main.pdf");
        }
    }

    async function loadFiles() {
        if (state.id === null) return;
        try {
            renderFiles(await api(urls.files + "/" + state.id));
        } catch (e) {
            fileList.replaceChildren(el("li", "sh-empty", e.message));
        }
    }

    async function removeFile(name) {
        if (!window.confirm("Delete " + name + " from the online folder?")) return;
        try {
            await api(urls.remove + "/" + state.id + "?name=" + encodeURIComponent(name), { method: "POST" });
            if (name === state.picture) {
                state.picture = "";
                coverPreview.hidden = true;
            }
            loadFiles();
        } catch (e) {
            fail(e);
        }
    }

    fileInput.addEventListener("change", async function () {
        const file = fileInput.files[0];
        fileInput.value = "";
        if (!file) return;

        try {
            await save();
            const form = new FormData();
            form.append("file", file);
            const result = await api(urls.upload + "/" + state.id, { method: "POST", body: form });

            await loadFiles();
            if (result.name.toLowerCase() === "main.tex") await loadSource();
            if (result.name.toLowerCase() === "main.pdf") showPdf("main.pdf");
            notify("Uploaded " + result.name + ".", true);
        } catch (e) {
            fail(e);
        }
    });

    // ---------- cover picture ----------

    function showCover() {
        if (state.id !== null && state.picture) {
            coverPreview.src = assetUrl(state.picture);
            coverPreview.hidden = false;
        } else {
            coverPreview.hidden = true;
        }
    }

    coverInput.addEventListener("change", async function () {
        const file = coverInput.files[0];
        coverInput.value = "";
        if (!file) return;

        try {
            await save();
            const form = new FormData();
            form.append("file", file);
            const result = await api(urls.cover + "/" + state.id, { method: "POST", body: form });
            state.picture = result.picture;
            showCover();
            loadFiles();
            notify("Picture updated.", true);
        } catch (e) {
            fail(e);
        }
    });

    // ---------- publish ----------

    function renderPublished() {
        pubState.textContent = state.published ? "published" : "draft";
        pubState.classList.toggle("is-live", state.published);
        publishBtn.textContent = state.published ? "unpublish" : "publish";
    }

    publishBtn.addEventListener("click", async function () {
        publishBtn.disabled = true;
        try {
            await save();
            const wanted = !state.published;
            const result = await api(urls.publish + "/" + state.id + "?publish=" + wanted, { method: "POST" });
            state.published = result.published;
            renderPublished();
            refreshSwitcher();
            notify(state.published ? "Published. It now shows in browse." : "Unpublished. It is hidden from browse.", true);
        } catch (e) {
            fail(e);
        } finally {
            publishBtn.disabled = false;
        }
    });

    // ---------- project switcher ----------

    async function refreshSwitcher() {
        try {
            const projects = await api(urls.mine);
            switcher.replaceChildren();

            const fresh = el("option", null, "New project");
            fresh.value = "";
            switcher.append(fresh);

            projects.forEach(function (project) {
                const option = el("option", null, (project.name || "Untitled") + (project.published ? "  \u2022 published" : ""));
                option.value = String(project.id);
                switcher.append(option);
            });
            switcher.value = state.id === null ? "" : String(state.id);
        } catch (e) {
            /* the switcher is a convenience; the editor still works without it */
        }
    }

    switcher.addEventListener("change", function () {
        if (state.dirty && !window.confirm("Leave without saving your changes?")) {
            switcher.value = state.id === null ? "" : String(state.id);
            return;
        }
        state.dirty = false; // already confirmed
        window.location.href = urls.editor + (switcher.value ? "/" + switcher.value : "");
    });

    // ---------- start ----------

    function projectReady() {
        uploadLabel.hidden = false;
        folderPath.textContent = (cfg.username || "") + "/" + state.folder;
        showCover();
        renderPublished();
        loadFiles();
    }

    async function loadSource() {
        try {
            const response = await fetch(urls.source + "/" + state.id, {
                credentials: "same-origin",
                cache: "no-store",
                headers: { "X-Requested-With": "fetch" }
            });
            if (response.status === 401) { window.location.href = urls.login; return; }
            if (!response.ok) {
                let message = "Could not load main.tex.";
                try { message = (await response.json()).error || message; } catch (e) { /* not JSON */ }
                throw new Error(message);
            }
            setSource(await response.text());
            setStatus("");
        } catch (e) {
            fail(e);
        }
    }

    saveBtn.addEventListener("click", saveClicked);
    compileBtn.addEventListener("click", compile);

    renderPublished();
    refreshSwitcher();

    if (state.id !== null) {
        projectReady();
        loadSource();
    } else {
        setSource(TEMPLATE);
    }
})();
