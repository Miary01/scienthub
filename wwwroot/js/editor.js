// Page script, loaded from the matching view in Views/ (see the <script> tag at its bottom).
// LaTeX editor | PDF preview | online folder + project form, with a publish dialog and the cover picker.
// New projects are made on the Projects/New page. Needs wwwroot/js/sh-common.js and wwwroot/js/cover-picker.js.
// Everything that comes from the server is written with textContent, never innerHTML.
(function () {
    "use strict";

    const cfg = document.body.dataset;
    const urls = {
        login: cfg.loginUrl, editor: cfg.editorUrl, mine: cfg.mineUrl, source: cfg.sourceUrl,
        files: cfg.filesUrl, asset: cfg.assetUrl, save: cfg.saveUrl, compile: cfg.compileUrl,
        upload: cfg.uploadUrl, cover: cfg.coverUrl, remove: cfg.deleteUrl, publish: cfg.publishUrl,
        newFolder: cfg.newfolderUrl, removeFolder: cfg.deletefolderUrl,
        home: cfg.homeUrl, create: cfg.newUrl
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
    const folderActions = $("folder-actions");
    const newFolderBtn = $("new-folder-btn");
    const fileInput = $("file-input");
    const coverBtn = $("cover-btn");
    const coverRemove = $("cover-remove");
    const coverEmpty = $("cover-empty");
    const coverPreview = $("cover-preview");
    const dlg = {
        box: $("publish-dialog"), lead: $("pub-lead"), check: $("pub-check"), log: $("pub-log"),
        go: $("pub-go"), asis: $("pub-asis"), unpublish: $("pub-unpublish"), close: $("pub-close"),
        x: $("pub-x"), importInput: $("pub-import"), lastLog: ""
    };
    const switcher = $("project-switch");
    const toast = $("sh-toast");

    const IMAGE_EXT = ["png", "jpg", "jpeg", "webp", "gif"];
    // Changing one of these after the PDF was made means the PDF is out of date.
    const INPUT_EXT = ["tex", "bib", "sty", "cls", "bst", "png", "jpg", "jpeg", "webp", "gif", "pdf", "eps"];

    const state = {
        id: cfg.id ? Number(cfg.id) : null,
        published: cfg.published === "true",
        picture: cfg.picture || "",
        folder: cfg.folder || "",
        dir: "",            // the sub-folder shown in the online folder panel, "" = the project folder
        dirty: false,
        texDirty: false     // main.tex was edited: only then is it sent on save (an untouched main.tex stays as it is)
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
            theme: "default",
            lineNumbers: true,
            lineWrapping: true,
            indentUnit: 2,
            tabSize: 2
        });
        cm.on("change", markTexDirty);
    } else {
        texArea.addEventListener("input", markTexDirty);
    }

    function getSource() { return cm ? cm.getValue() : texArea.value; }
    function setSource(text) {
        if (cm) { cm.setValue(text); cm.clearHistory(); } else { texArea.value = text; }
        state.dirty = false;
        state.texDirty = false;
        setStatus("");
    }

    function markTexDirty() {
        state.texDirty = true;
        markDirty();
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

        const sent = state.texDirty ? getSource() : null;
        const payload = { id: state.id, name: name, description: descInput.value, topic: topicInput.value };
        if (sent !== null) payload.tex = sent;

        const result = await api(urls.save, {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify(payload)
        });

        const wasNew = state.id === null;
        state.id = result.id;
        state.folder = result.folder || state.folder;
        state.dirty = false;
        if (sent !== null && getSource() === sent) state.texDirty = false;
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

    // Saves, compiles and shows the PDF. True when the PDF was made.
    async function runCompile() {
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
                return true;
            }
            dlg.lastLog = result.log || "";
            setStatus("compile failed");
            notify("LaTeX reported errors. See the compiler log.");
            return false;
        } catch (e) {
            setStatus("");
            fail(e);
            return false;
        } finally {
            compileBtn.disabled = false;
        }
    }

    async function compile() {
        if (await runCompile()) notify("Compiled.", true);
    }

    // ---------- online folder ----------

    let pdfShown = false;

    function extensionOf(name) {
        const dot = name.lastIndexOf(".");
        return dot < 0 ? "" : name.slice(dot + 1).toLowerCase();
    }

    // "figures" + "a.png" -> "figures/a.png"; in the project folder the name stays as it is.
    function joinPath(dir, name) {
        return dir ? dir + "/" + name : name;
    }

    // Opens a sub-folder in the panel. "" is the project folder.
    function openDir(dir) {
        state.dir = dir;
        loadFiles();
    }

    // username / project folder / sub-folder / ... - every part is a button that jumps back to that level.
    function renderCrumbs() {
        folderPath.replaceChildren();

        const parts = state.dir ? state.dir.split("/") : [];
        const levels = [{ label: (cfg.username || "") + "/" + state.folder, dir: "" }];
        parts.forEach(function (part, index) {
            levels.push({ label: part, dir: parts.slice(0, index + 1).join("/") });
        });

        levels.forEach(function (level, index) {
            if (index > 0) folderPath.append(el("span", "ed-crumb-sep", "/"));

            const last = index === levels.length - 1;
            const crumb = el("button", "ed-crumb", level.label);
            crumb.type = "button";
            if (last) {
                crumb.disabled = true;
                crumb.setAttribute("aria-current", "location");
            } else {
                crumb.addEventListener("click", function () { openDir(level.dir); });
            }
            folderPath.append(crumb);
        });
    }

    function fileIcon(label, folder) {
        return el("span", folder ? "ed-file-icon is-folder" : "ed-file-icon", label);
    }

    function removeButton(title, handler) {
        const remove = el("button", "ed-file-remove", "\u00D7");
        remove.type = "button";
        remove.title = title;
        remove.setAttribute("aria-label", title);
        remove.addEventListener("click", handler);
        return remove;
    }

    function renderFiles(listing) {
        const entries = (listing && listing.entries) || [];
        fileList.replaceChildren();
        renderCrumbs();

        // ".." goes one level up, like in any file manager.
        if (state.dir) {
            const up = el("li", "ed-file");
            up.append(fileIcon("..", true));
            const upLink = el("button", "ed-file-name ed-file-open", "up one folder");
            upLink.type = "button";
            upLink.addEventListener("click", function () {
                openDir(state.dir.split("/").slice(0, -1).join("/"));
            });
            up.append(upLink);
            fileList.append(up);
        }

        if (!entries.length) {
            fileList.append(el("li", "sh-empty", state.dir ? "This folder is empty." : "The folder is empty."));
            return;
        }

        entries.forEach(function (entry) {
            const path = joinPath(state.dir, entry.name);
            const row = el("li", "ed-file");

            if (entry.isDirectory) {
                row.append(fileIcon("dir", true));

                const open = el("button", "ed-file-name ed-file-open", entry.name + "/");
                open.type = "button";
                open.addEventListener("click", function () { openDir(path); });
                row.append(open);

                row.append(el("span", "ed-file-size", "folder"));
                row.append(removeButton("Delete folder " + path, function () { removeFolder(path); }));
                fileList.append(row);
                return;
            }

            const ext = extensionOf(entry.name);
            row.append(fileIcon(ext ? ext.slice(0, 4) : "file", false));

            const link = el("a", "ed-file-name", entry.name);
            link.href = state.id ? assetUrl(path) : "#";
            if (path.toLowerCase() === "main.tex") {
                link.removeAttribute("href"); // the editor already shows it
            } else if (ext === "pdf") {
                link.addEventListener("click", function (event) {
                    event.preventDefault();
                    showPdf(path);
                });
            } else {
                link.target = "_blank";
                link.rel = "noopener noreferrer";
            }
            row.append(link);

            row.append(el("span", "ed-file-size", formatSize(entry.size)));

            if (path.toLowerCase() !== "main.tex") {
                row.append(removeButton("Delete " + path, function () { removeFile(path); }));
            }
            fileList.append(row);
        });

        if (!pdfShown && !state.dir &&
            entries.some(function (e) { return !e.isDirectory && e.name.toLowerCase() === "main.pdf"; })) {
            pdfShown = true;
            showPdf("main.pdf");
        }
    }

    async function loadFiles() {
        if (state.id === null) return;
        try {
            renderFiles(await api(urls.files + "/" + state.id + "?path=" + encodeURIComponent(state.dir)));
        } catch (e) {
            renderCrumbs();
            fileList.replaceChildren(el("li", "sh-empty", e.message));
        }
    }

    async function removeFile(path) {
        if (!window.confirm("Delete " + path + " from the online folder?")) return;
        try {
            await api(urls.remove + "/" + state.id + "?name=" + encodeURIComponent(path), { method: "POST" });
            if (path === state.picture) {
                state.picture = "";
                showCover();
            }
            loadFiles();
        } catch (e) {
            fail(e);
        }
    }

    async function removeFolder(path) {
        if (!window.confirm("Delete the folder " + path + "? Only an empty folder can be deleted.")) return;
        try {
            await api(urls.removeFolder + "/" + state.id + "?path=" + encodeURIComponent(path), { method: "POST" });
            loadFiles();
        } catch (e) {
            fail(e);
        }
    }

    newFolderBtn.addEventListener("click", async function () {
        const name = (window.prompt("Name of the new folder (letters, digits, . _ - only):") || "").trim();
        if (!name) return;

        try {
            await save();
            await api(urls.newFolder + "/" + state.id + "?path=" + encodeURIComponent(joinPath(state.dir, name)), { method: "POST" });
            await loadFiles();
            notify("Folder " + name + " created.", true);
        } catch (e) {
            fail(e);
        }
    });

    fileInput.addEventListener("change", async function () {
        const file = fileInput.files[0];
        fileInput.value = "";
        if (!file) return;

        try {
            await save();
            const form = new FormData();
            form.append("dir", state.dir);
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
        const has = state.id !== null && !!state.picture;
        coverPreview.hidden = !has;
        coverEmpty.hidden = has;
        coverRemove.hidden = !has;
        if (has) coverPreview.src = assetUrl(state.picture);
    }

    // The pictures of the project: the project folder and the folders directly inside it.
    async function projectImages() {
        const found = [];
        const listing = await api(urls.files + "/" + state.id + "?path=");
        const folders = listing.entries.filter(function (e) { return e.isDirectory; }).slice(0, 8);

        function take(dir, entries) {
            entries.forEach(function (e) {
                if (e.isDirectory || IMAGE_EXT.indexOf(extensionOf(e.name)) < 0) return;
                const path = joinPath(dir, e.name);
                found.push({ label: path, url: urls.asset + "/" + state.id + "?name=" + encodeURIComponent(path) + "&v=" + Date.parse(e.modified) });
            });
        }

        take("", listing.entries);
        for (const folder of folders) {
            const inside = await api(urls.files + "/" + state.id + "?path=" + encodeURIComponent(folder.name));
            take(folder.name, inside.entries);
        }
        return found;
    }

    // Opens the picker and saves the result as the project picture. True when a picture was saved.
    async function chooseCover() {
        const blob = await window.ShCover.choose({
            title: nameInput.value.trim() || "Untitled",
            images: projectImages
        });
        if (!blob) return false;

        try {
            const form = new FormData();
            form.append("file", blob, "cover.jpg");
            const result = await api(urls.cover + "/" + state.id, { method: "POST", body: form });
            state.picture = result.picture;
            showCover();
            loadFiles();
            notify("Picture updated.", true);
            return true;
        } catch (e) {
            fail(e);
            return false;
        }
    }

    coverBtn.addEventListener("click", chooseCover);

    coverRemove.addEventListener("click", async function () {
        if (!state.picture || !window.confirm("Remove the project picture?")) return;
        try {
            await api(urls.remove + "/" + state.id + "?name=" + encodeURIComponent(state.picture), { method: "POST" });
            state.picture = "";
            showCover();
            loadFiles();
        } catch (e) {
            fail(e);
        }
    });

    // ---------- publish ----------

    function renderPublished() {
        pubState.textContent = state.published ? "published" : "draft";
        pubState.classList.toggle("is-live", state.published);
        publishBtn.textContent = state.published ? "manage\u2026" : "publish\u2026";
    }

    // The files in the project folder itself (not the sub-folder open in the panel).
    async function rootFiles() {
        const listing = await api(urls.files + "/" + state.id + "?path=");
        return listing.entries.filter(function (e) { return !e.isDirectory; });
    }

    // What the PDF looks like right now: missing, out of date, or good.
    function pdfInfo(files) {
        const pdf = files.find(function (f) { return f.name.toLowerCase() === "main.pdf"; });
        if (!pdf) return { exists: false, stale: false, modified: null };

        const made = Date.parse(pdf.modified);
        const newer = files.some(function (f) {
            const name = f.name.toLowerCase();
            return name !== "main.pdf" && !(state.picture && name === state.picture.toLowerCase()) &&
                INPUT_EXT.indexOf(extensionOf(name)) >= 0 && Date.parse(f.modified) > made + 2000;
        });
        return { exists: true, stale: state.texDirty || newer, modified: new Date(made) };
    }

    function checkItem(kind, text, action) {
        const marks = { ok: "\u2713", auto: "\u2192", hint: "!", todo: "\u2717" };
        const item = el("li", "ed-check-item is-" + kind);
        item.append(el("span", "ed-check-mark", marks[kind]));
        item.append(el("span", "ed-check-text", text));
        if (action) {
            const button = el("button", "sh-btn", action.label);
            button.type = "button";
            button.addEventListener("click", action.run);
            item.append(button);
        }
        return item;
    }

    async function renderPublishDialog() {
        let info;
        try {
            info = pdfInfo(await rootFiles());
        } catch (e) {
            dlg.log.hidden = false;
            dlg.log.textContent = e.message;
            return;
        }

        const named = nameInput.value.trim().length > 0;
        const items = [];

        items.push(named
            ? checkItem("ok", "Project name: " + nameInput.value.trim())
            : checkItem("todo", "The project needs a name."));

        if (!info.exists) {
            items.push(checkItem("auto", "No PDF yet. It will be compiled from main.tex when you publish."));
        } else if (info.stale) {
            items.push(checkItem("auto", "The PDF is older than your latest changes. It will be compiled again when you publish."));
        } else {
            items.push(checkItem("ok", "The PDF is up to date (made " + info.modified.toLocaleString([], {
                day: "numeric", month: "short", hour: "2-digit", minute: "2-digit"
            }) + ")."));
        }

        items.push(descInput.value.trim()
            ? checkItem("ok", "Description added.")
            : checkItem("hint", "No description. A sentence or two helps people decide to open it."));
        items.push(topicInput.value.trim()
            ? checkItem("ok", "Topic: " + topicInput.value.trim())
            : checkItem("hint", "No topic. Readers browse by topic."));
        items.push(state.picture
            ? checkItem("ok", "Picture chosen.")
            : checkItem("hint", "No picture. Projects with a picture stand out in browse.", {
                label: "choose picture",
                run: async function () {
                    if (await chooseCover()) renderPublishDialog();
                }
            }));

        dlg.check.replaceChildren.apply(dlg.check, items);

        dlg.lead.textContent = state.published
            ? "This project is published: everyone can find it in browse and read its PDF."
            : "Publishing shows the project in browse, with its picture and a link to the PDF. You can unpublish at any time.";

        const needsPdf = !info.exists || info.stale;
        dlg.go.textContent = state.published
            ? "recompile and update"
            : (needsPdf ? (info.exists ? "recompile and publish" : "compile and publish") : "publish");
        dlg.go.hidden = state.published && !needsPdf;
        dlg.go.disabled = !named;
        dlg.asis.hidden = state.published || !(info.exists && info.stale);
        dlg.unpublish.hidden = !state.published;
    }

    function showDialogLog(text) {
        dlg.log.hidden = !text;
        dlg.log.textContent = text || "";
    }

    function openPublish() {
        showDialogLog("");
        if (!dlg.box.open) dlg.box.showModal();
        renderPublishDialog();
    }

    async function sendPublish(publish) {
        const result = await api(urls.publish + "/" + state.id + "?publish=" + publish, { method: "POST" });
        state.published = result.published;
        renderPublished();
        refreshSwitcher();
        await renderPublishDialog();
        return result.published;
    }

    // Publish (or update) with whatever PDF is needed. `useCurrentPdf` keeps an existing PDF as it is.
    async function publishFlow(useCurrentPdf) {
        dlg.go.disabled = true;
        dlg.asis.disabled = true;
        showDialogLog("");
        try {
            await save();

            const info = pdfInfo(await rootFiles());
            if (!info.exists || (info.stale && !useCurrentPdf)) {
                dlg.lastLog = "";
                if (!await runCompile()) {
                    showDialogLog("LaTeX could not make the PDF, so nothing was published.\n\n" +
                        (dlg.lastLog || "See the compiler log under the PDF."));
                    return;
                }
            }

            if (!state.published) {
                await sendPublish(true);
                notify("Published. It now shows in browse.", true);
                dlg.lead.replaceChildren(document.createTextNode("Published. Everyone can now find it in browse. "));
                const link = el("a", "sh-pub-link", "Open browse");
                link.href = urls.home + "#home";
                dlg.lead.append(link);
            } else {
                notify("Updated. The published PDF is the new one.", true);
                await renderPublishDialog();
            }
        } catch (e) {
            if (e.message !== "signed out") showDialogLog(e.message || "Something went wrong.");
        } finally {
            dlg.go.disabled = !nameInput.value.trim();
            dlg.asis.disabled = false;
        }
    }

    publishBtn.addEventListener("click", openPublish);
    dlg.go.addEventListener("click", function () { publishFlow(false); });
    dlg.asis.addEventListener("click", function () { publishFlow(true); });
    dlg.close.addEventListener("click", function () { dlg.box.close(); });
    dlg.x.addEventListener("click", function () { dlg.box.close(); });
    dlg.box.addEventListener("click", function (event) {
        if (event.target === dlg.box) dlg.box.close();
    });

    dlg.unpublish.addEventListener("click", async function () {
        dlg.unpublish.disabled = true;
        try {
            await sendPublish(false);
            notify("Unpublished. It is hidden from browse.", true);
        } catch (e) {
            showDialogLog(e.message || "Something went wrong.");
        } finally {
            dlg.unpublish.disabled = false;
        }
    });

    // a finished PDF from somewhere else: stored as main.pdf, ready to publish without LaTeX
    dlg.importInput.addEventListener("change", async function () {
        const file = dlg.importInput.files[0];
        dlg.importInput.value = "";
        if (!file) return;

        try {
            const form = new FormData();
            form.append("dir", "");
            form.append("file", file, "main.pdf");
            await api(urls.upload + "/" + state.id, { method: "POST", body: form });
            await loadFiles();
            showPdf("main.pdf");
            showDialogLog("");
            await renderPublishDialog();
            notify("PDF imported. It is now main.pdf.", true);
        } catch (e) {
            fail(e);
        }
    });

    // ---------- project switcher ----------

    async function refreshSwitcher() {
        try {
            const projects = await api(urls.mine);
            switcher.replaceChildren();

            const fresh = el("option", null, "+ New project");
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
        window.location.href = switcher.value ? urls.editor + "/" + switcher.value : urls.create;
    });

    // ---------- start ----------

    function projectReady() {
        folderActions.hidden = false;
        renderCrumbs();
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
        // the new-project page sends people here with #publish after importing a finished PDF
        if (window.location.hash === "#publish") {
            window.history.replaceState(null, "", window.location.pathname + window.location.search);
            openPublish();
        }
    } else {
        setSource(TEMPLATE);
    }
})();
