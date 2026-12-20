// Page script, loaded from the matching view in Views/ (see the <script> tag at its bottom).
// One form to start a project: name, topic, template, optional picture and optional finished PDF.
// The project is created first, then the picture and PDF are added to its folder, then the editor opens.
// Needs wwwroot/js/sh-common.js and wwwroot/js/cover-picker.js. Everything typed goes in with textContent.
(function () {
    "use strict";

    const cfg = document.body.dataset;
    const el = window.Sh.el;
    const notify = window.Sh.notify;
    const api = window.Sh.api;
    const $ = function (id) { return document.getElementById(id); };

    const form = $("new-form");
    const nameInput = $("project-name");
    const nameError = $("name-error");
    const topicInput = $("project-topic");
    const descInput = $("project-description");
    const descCount = $("desc-count");
    const createBtn = $("create-btn");
    const statusEl = $("create-status");
    const after = $("create-after");
    const coverBtn = $("cover-btn");
    const coverRemove = $("cover-remove");
    const coverBox = $("cover-preview");
    const coverEmpty = $("cover-empty");
    const pdfInput = $("pdf-input");
    const pdfName = $("pdf-name");
    const pdfRemove = $("pdf-remove");

    const pv = { title: $("pv-title"), topic: $("pv-topic"), desc: $("pv-desc"), cover: $("pv-cover") };

    let coverBlob = null;
    let coverUrl = null;
    let pdfFile = null;
    let busy = false;
    let createdId = null;

    // ---------- preview ----------

    function updatePreview() {
        pv.title.textContent = nameInput.value.trim() || "Untitled publication";

        const topic = topicInput.value.trim();
        pv.topic.textContent = topic;
        pv.topic.hidden = !topic;

        const desc = descInput.value.trim();
        pv.desc.textContent = desc;
        pv.desc.hidden = !desc;

        descCount.textContent = descInput.value.length + " / 2000";

        if (coverUrl) {
            pv.cover.src = coverUrl;
            pv.cover.hidden = false;
        } else {
            pv.cover.hidden = true;
        }
    }

    [nameInput, topicInput, descInput].forEach(function (input) {
        input.addEventListener("input", function () {
            if (input === nameInput) showNameError("");
            updatePreview();
        });
    });

    document.querySelectorAll("#topic-chips .nw-chip").forEach(function (chip) {
        chip.addEventListener("click", function () {
            topicInput.value = chip.dataset.topic;
            updatePreview();
        });
    });

    function showNameError(text) {
        nameError.textContent = text;
        nameError.hidden = !text;
        nameInput.setAttribute("aria-invalid", text ? "true" : "false");
    }

    // ---------- picture ----------

    function setCover(blob) {
        if (coverUrl) URL.revokeObjectURL(coverUrl);
        coverBlob = blob;
        coverUrl = blob ? URL.createObjectURL(blob) : null;

        coverBox.hidden = !coverUrl;
        coverEmpty.hidden = !!coverUrl;
        coverRemove.hidden = !coverUrl;
        if (coverUrl) coverBox.src = coverUrl;
        updatePreview();
    }

    coverBtn.addEventListener("click", async function () {
        const blob = await window.ShCover.choose({ title: nameInput.value.trim() || "Untitled" });
        if (blob) setCover(blob);
    });
    coverRemove.addEventListener("click", function () { setCover(null); });

    // ---------- PDF ----------

    function setPdf(file) {
        pdfFile = file;
        pdfName.textContent = file ? file.name + " (" + window.Sh.formatSize(file.size) + ")" : "None. You can write and compile in the editor instead.";
        pdfRemove.hidden = !file;
    }

    pdfInput.addEventListener("change", function () {
        const file = pdfInput.files[0];
        pdfInput.value = "";
        if (!file) return;
        if (file.size > 10 * 1024 * 1024) {
            notify("PDF files are limited to 10 MB.");
            return;
        }
        setPdf(file);
    });
    pdfRemove.addEventListener("click", function () { setPdf(null); });

    // ---------- create ----------

    function template() {
        const chosen = document.querySelector('input[name="template"]:checked');
        return chosen ? chosen.value : "article";
    }

    function openLink(id, withPublish) {
        return cfg.editorUrl + "/" + id + (withPublish ? "#publish" : "");
    }

    form.addEventListener("submit", async function (event) {
        event.preventDefault();
        if (busy) return;

        const name = nameInput.value.trim();
        if (!name) {
            showNameError("Give the project a name.");
            nameInput.focus();
            return;
        }

        busy = true;
        createBtn.disabled = true;
        after.hidden = true;
        const warnings = [];

        try {
            if (createdId === null) {
                statusEl.textContent = "creating the project\u2026";
                const created = await api(cfg.saveUrl, {
                    method: "POST",
                    headers: { "Content-Type": "application/json" },
                    body: JSON.stringify({
                        id: null,
                        name: name,
                        description: descInput.value,
                        topic: topicInput.value,
                        template: template()
                    })
                });
                createdId = created.id;
            }

            if (coverBlob) {
                statusEl.textContent = "saving the picture\u2026";
                try {
                    const data = new FormData();
                    data.append("file", coverBlob, "cover.jpg");
                    await api(cfg.coverUrl + "/" + createdId, { method: "POST", body: data });
                    setCover(null);
                } catch (e) {
                    warnings.push("The picture could not be saved: " + e.message + " You can add it in the editor.");
                    setCover(null);
                }
            }

            let pdfDone = false;
            if (pdfFile) {
                statusEl.textContent = "uploading the PDF\u2026";
                try {
                    const data = new FormData();
                    data.append("file", pdfFile, "main.pdf");
                    data.append("dir", "");
                    await api(cfg.uploadUrl + "/" + createdId, { method: "POST", body: data });
                    pdfDone = true;
                    setPdf(null);
                } catch (e) {
                    warnings.push("The PDF could not be uploaded: " + e.message + " You can import it from the editor.");
                    setPdf(null);
                }
            }

            if (!warnings.length) {
                statusEl.textContent = "opening the editor\u2026";
                window.location.href = openLink(createdId, pdfDone);
                return;
            }

            statusEl.textContent = "";
            after.replaceChildren(el("p", null, "The project was created, but:"));
            warnings.forEach(function (text) { after.append(el("p", "ed-error", text)); });
            const link = el("a", "sh-btn", "open the project");
            link.href = openLink(createdId, false);
            after.append(link);
            after.hidden = false;
        } catch (e) {
            statusEl.textContent = "";
            window.Sh.fail(e);
            busy = false;
            createBtn.disabled = false;
            return;
        }

        busy = false;
    });

    // Once the project exists, pressing the button again would only add the missing pieces.
    updatePreview();
})();
