// Picture picker for a project's cover. Used by the new-project page and the editor.
//
//   ShCover.choose({ title: "My paper", images: async () => [{ label: "figures/plot.png", url: "..." }] })
//     -> Promise<Blob | null>      a 1200 x 630 JPEG, or null when the visitor cancelled
//
// Three ways to get a picture, so nobody has to open an image editor first:
//   Upload     any picture from the computer (drag it in or browse); it is cropped and shrunk here
//   Project    an image already in the project folder (only when `images` is given)
//   Generate   a drawn cover from a palette and the project title, when there is no picture at all
// The crop is a "fill the frame" or "show the whole picture" choice plus zoom and drag, with a live preview.
(function () {
    "use strict";

    const W = 1200;
    const H = 630;
    const MAX_SOURCE_BYTES = 25 * 1024 * 1024;

    // ---------- geometry (pure) ----------

    // Where to draw an iw x ih picture inside a w x h frame. view = { mode: "fill" | "fit", zoom, ox, oy };
    // ox / oy are the drag offset as a fraction of the frame. A picture bigger than the frame always covers it.
    function place(w, h, iw, ih, view) {
        const base = view.mode === "fit" ? Math.min(w / iw, h / ih) : Math.max(w / iw, h / ih);
        const scale = base * view.zoom;
        const dw = iw * scale;
        const dh = ih * scale;
        let dx = (w - dw) / 2 + view.ox * w;
        let dy = (h - dh) / 2 + view.oy * h;
        dx = dw >= w ? Math.min(0, Math.max(w - dw, dx)) : (w - dw) / 2;
        dy = dh >= h ? Math.min(0, Math.max(h - dh, dy)) : (h - dh) / 2;
        return { dx: dx, dy: dy, dw: dw, dh: dh };
    }

    // ---------- drawn covers ----------

    function hash(text) {
        let value = 2166136261;
        for (let i = 0; i < text.length; i++) {
            value ^= text.charCodeAt(i);
            value = Math.imul(value, 16777619);
        }
        return value >>> 0;
    }

    function random(seed) {
        let a = seed >>> 0;
        return function () {
            a = (a + 0x6D2B79F5) | 0;
            let t = Math.imul(a ^ (a >>> 15), 1 | a);
            t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
            return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
        };
    }

    // a / b: background gradient, accent: line and shape colour, dark: the background is dark (light text on it)
    const PALETTES = [
        { name: "Deep sea", a: "#0b2545", b: "#13315c", accent: "#8da9c4", dark: true },
        { name: "Aurora", a: "#0f2027", b: "#2c5364", accent: "#4cc9f0", dark: true },
        { name: "Violet", a: "#2d1b69", b: "#5b3cc4", accent: "#c4b5fd", dark: true },
        { name: "Forest", a: "#0b3d2e", b: "#1f6f50", accent: "#7be0ad", dark: true },
        { name: "Ember", a: "#2d132c", b: "#b5362f", accent: "#ffd166", dark: true },
        { name: "Paper", a: "#f6efe0", b: "#e6d5b3", accent: "#9a5b1f", dark: false },
        { name: "Mist", a: "#eef3f8", b: "#cbd9e8", accent: "#1f4e79", dark: false },
        { name: "Ink", a: "#16161d", b: "#2b2d42", accent: "#ef476f", dark: true }
    ];

    // Each pattern draws on top of the gradient with the palette accent. Sizes are relative to the frame.
    const PATTERNS = [
        function grid(ctx, w, h, pal, rnd) {
            const u = Math.min(w, h);
            const step = u / 9;
            ctx.strokeStyle = pal.accent;
            ctx.globalAlpha = 0.22;
            ctx.lineWidth = Math.max(1, u / 300);
            for (let x = 0; x <= w; x += step) { ctx.beginPath(); ctx.moveTo(x, 0); ctx.lineTo(x, h); ctx.stroke(); }
            for (let y = 0; y <= h; y += step) { ctx.beginPath(); ctx.moveTo(0, y); ctx.lineTo(w, y); ctx.stroke(); }
            ctx.fillStyle = pal.accent;
            for (let i = 0; i < 9; i++) {
                ctx.globalAlpha = 0.12 + rnd() * 0.3;
                ctx.fillRect(Math.floor(rnd() * (w / step)) * step, Math.floor(rnd() * (h / step)) * step, step, step);
            }
        },
        function rings(ctx, w, h, pal, rnd) {
            const u = Math.min(w, h);
            const cx = w * (0.55 + rnd() * 0.35);
            const cy = h * (0.2 + rnd() * 0.6);
            ctx.strokeStyle = pal.accent;
            ctx.lineWidth = Math.max(1, u / 220);
            for (let r = u * 0.08; r < w * 1.1; r += u * 0.075) {
                ctx.globalAlpha = Math.max(0.05, 0.5 - r / (w * 1.6));
                ctx.beginPath(); ctx.arc(cx, cy, r, 0, Math.PI * 2); ctx.stroke();
            }
        },
        function waves(ctx, w, h, pal, rnd) {
            const u = Math.min(w, h);
            ctx.strokeStyle = pal.accent;
            ctx.lineWidth = Math.max(1, u / 160);
            const phase = rnd() * Math.PI * 2;
            for (let line = 0; line < 9; line++) {
                ctx.globalAlpha = 0.15 + line * 0.05;
                ctx.beginPath();
                for (let x = 0; x <= w; x += w / 80) {
                    const y = h * (0.15 + line * 0.085) + Math.sin(x / w * Math.PI * 3 + phase + line * 0.5) * u * 0.07;
                    if (x === 0) ctx.moveTo(x, y); else ctx.lineTo(x, y);
                }
                ctx.stroke();
            }
        },
        function dots(ctx, w, h, pal, rnd) {
            const u = Math.min(w, h);
            const step = u / 14;
            const tilt = rnd();
            ctx.fillStyle = pal.accent;
            for (let y = step / 2; y < h; y += step) {
                for (let x = step / 2; x < w; x += step) {
                    const t = (x / w) * (0.4 + tilt * 0.6) + (y / h) * (1 - tilt) * 0.6;
                    ctx.globalAlpha = 0.5;
                    ctx.beginPath(); ctx.arc(x, y, step * 0.42 * t, 0, Math.PI * 2); ctx.fill();
                }
            }
        },
        function constellation(ctx, w, h, pal, rnd) {
            const u = Math.min(w, h);
            const points = [];
            for (let i = 0; i < 34; i++) points.push([rnd() * w, rnd() * h]);
            ctx.strokeStyle = pal.accent;
            ctx.lineWidth = Math.max(1, u / 300);
            for (let i = 0; i < points.length; i++) {
                for (let j = i + 1; j < points.length; j++) {
                    const d = Math.hypot(points[i][0] - points[j][0], points[i][1] - points[j][1]);
                    if (d < u * 0.34) {
                        ctx.globalAlpha = 0.45 * (1 - d / (u * 0.34));
                        ctx.beginPath(); ctx.moveTo(points[i][0], points[i][1]); ctx.lineTo(points[j][0], points[j][1]); ctx.stroke();
                    }
                }
            }
            ctx.fillStyle = pal.accent;
            points.forEach(function (p) {
                ctx.globalAlpha = 0.85;
                ctx.beginPath(); ctx.arc(p[0], p[1], u * (0.008 + rnd() * 0.012), 0, Math.PI * 2); ctx.fill();
            });
        },
        function stripes(ctx, w, h, pal, rnd) {
            const u = Math.min(w, h);
            const gap = u / 7;
            ctx.fillStyle = pal.accent;
            ctx.translate(w / 2, h / 2);
            ctx.rotate(-0.5 + rnd() * 0.3);
            for (let x = -w; x < w; x += gap) {
                ctx.globalAlpha = 0.1 + rnd() * 0.22;
                ctx.fillRect(x, -w, gap * 0.45, w * 2);
            }
        },
        function blobs(ctx, w, h, pal, rnd) {
            const u = Math.min(w, h);
            ctx.fillStyle = pal.accent;
            for (let i = 0; i < 6; i++) {
                ctx.globalAlpha = 0.1 + rnd() * 0.2;
                ctx.beginPath();
                ctx.arc(rnd() * w, rnd() * h, u * (0.12 + rnd() * 0.3), 0, Math.PI * 2);
                ctx.fill();
            }
        },
        function triangles(ctx, w, h, pal, rnd) {
            const u = Math.min(w, h);
            const step = u / 6;
            ctx.fillStyle = pal.accent;
            for (let y = 0; y < h + step; y += step) {
                for (let x = 0; x < w + step; x += step) {
                    ctx.globalAlpha = rnd() * 0.3;
                    ctx.beginPath();
                    ctx.moveTo(x, y); ctx.lineTo(x + step, y); ctx.lineTo(x, y + step);
                    ctx.closePath(); ctx.fill();
                    ctx.globalAlpha = rnd() * 0.22;
                    ctx.beginPath();
                    ctx.moveTo(x + step, y); ctx.lineTo(x + step, y + step); ctx.lineTo(x, y + step);
                    ctx.closePath(); ctx.fill();
                }
            }
        }
    ];

    function wrap(ctx, text, maxWidth, maxLines) {
        const words = text.split(/\s+/).filter(Boolean);
        const lines = [];
        let line = "";
        for (let i = 0; i < words.length; i++) {
            const attempt = line ? line + " " + words[i] : words[i];
            if (line && ctx.measureText(attempt).width > maxWidth) {
                lines.push(line);
                line = words[i];
            } else {
                line = attempt;
            }
        }
        if (line) lines.push(line);
        if (lines.length > maxLines) {
            const kept = lines.slice(0, maxLines);
            kept[maxLines - 1] = kept[maxLines - 1].replace(/\s*\S*$/, "") + "\u2026";
            return kept;
        }
        return lines;
    }

    function drawTitle(ctx, w, h, title, pal) {
        const size = Math.round(h * 0.095);
        const shade = ctx.createLinearGradient(0, h * 0.45, 0, h);
        shade.addColorStop(0, "rgba(0,0,0,0)");
        shade.addColorStop(1, pal.dark ? "rgba(0,0,0,0.55)" : "rgba(255,255,255,0.6)");
        ctx.globalAlpha = 1;
        ctx.fillStyle = shade;
        ctx.fillRect(0, h * 0.45, w, h * 0.55);

        ctx.font = "700 " + size + "px system-ui, -apple-system, 'Segoe UI', sans-serif";
        ctx.textBaseline = "alphabetic";
        ctx.fillStyle = pal.dark ? "#ffffff" : "#15202b";
        const lines = wrap(ctx, title, w * 0.88, 3);
        const lineHeight = size * 1.2;
        let y = h * 0.93 - (lines.length - 1) * lineHeight;
        lines.forEach(function (line) {
            ctx.fillText(line, w * 0.06, y);
            y += lineHeight;
        });
    }

    // style: { index: palette/pattern number, seed: number, title: string or "" }
    function drawGenerated(ctx, w, h, style) {
        const pal = PALETTES[style.index % PALETTES.length];
        const rnd = random(style.seed + style.index * 7919);

        const background = ctx.createLinearGradient(0, 0, w, h);
        background.addColorStop(0, pal.a);
        background.addColorStop(1, pal.b);
        ctx.globalAlpha = 1;
        ctx.fillStyle = background;
        ctx.fillRect(0, 0, w, h);

        ctx.save();
        PATTERNS[style.index % PATTERNS.length](ctx, w, h, pal, rnd);
        ctx.restore();

        ctx.globalAlpha = 1;
        if (style.title) drawTitle(ctx, w, h, style.title, pal);
    }

    // ---------- the dialog ----------

    function el(tag, className, text) { return window.Sh.el(tag, className, text); }

    function loadImage(url) {
        return new Promise(function (resolve, reject) {
            const img = new Image();
            img.decoding = "async";
            img.onload = function () { resolve(img); };
            img.onerror = function () { reject(new Error("That file could not be read as a picture. Use a PNG, JPG or WEBP image.")); };
            img.src = url;
        });
    }

    function choose(options) {
        const opts = options || {};
        const title = (opts.title || "").trim() || "Untitled";

        return new Promise(function (resolve) {
            let picked = null;
            let source = null; // { kind: "image", img, view } or { kind: "generated" }
            const generated = { index: 0, seed: hash(title), withTitle: false };
            let objectUrl = null;

            const dialog = el("dialog", "sh-dialog sh-picker");
            dialog.setAttribute("aria-labelledby", "picker-title");

            // header
            const head = el("div", "sh-dialog-head");
            head.append(el("h2", "sh-dialog-title", "Choose a picture"));
            head.firstChild.id = "picker-title";
            const closeX = el("button", "sh-dialog-x", "\u00D7");
            closeX.type = "button";
            closeX.setAttribute("aria-label", "Close");
            head.append(closeX);

            const tips = el("ul", "sh-picker-tips");
            [
                "Simple works best: a key figure, plot or diagram from your work still reads at thumbnail size.",
                "The cover is a wide 1200 \u00D7 630 picture. Pictures are cropped and shrunk for you, so any size is fine.",
                "No picture yet? Generate a cover from the project title."
            ].forEach(function (line) { tips.append(el("li", null, line)); });

            // tabs
            const tabs = el("div", "sh-picker-tabs");
            tabs.setAttribute("role", "tablist");
            const panels = {};
            const tabButtons = {};

            function addTab(key, label) {
                const button = el("button", "sh-picker-tab", label);
                button.type = "button";
                button.setAttribute("role", "tab");
                button.addEventListener("click", function () { selectTab(key); });
                tabs.append(button);
                tabButtons[key] = button;
                const panel = el("div", "sh-picker-panel");
                panel.setAttribute("role", "tabpanel");
                panels[key] = panel;
                return panel;
            }

            function selectTab(key) {
                Object.keys(panels).forEach(function (name) {
                    const active = name === key;
                    panels[name].hidden = !active;
                    tabButtons[name].classList.toggle("is-active", active);
                    tabButtons[name].setAttribute("aria-selected", active ? "true" : "false");
                });
                if (key === "generate") useGenerated();
            }

            // preview
            const preview = el("canvas", "sh-picker-preview");
            preview.width = 600;
            preview.height = 315;
            preview.setAttribute("role", "img");
            preview.setAttribute("aria-label", "Preview of the cover");
            const previewNote = el("p", "sh-picker-note", "Choose a picture, then adjust it here.");
            const error = el("p", "sh-picker-error");
            error.hidden = true;

            // image controls
            const controls = el("div", "sh-picker-controls");
            controls.hidden = true;
            const fillLabel = el("label", "sh-picker-radio");
            const fillInput = el("input");
            fillInput.type = "radio"; fillInput.name = "picker-mode"; fillInput.value = "fill"; fillInput.checked = true;
            fillLabel.append(fillInput, document.createTextNode(" fill the frame"));
            const fitLabel = el("label", "sh-picker-radio");
            const fitInput = el("input");
            fitInput.type = "radio"; fitInput.name = "picker-mode"; fitInput.value = "fit";
            fitLabel.append(fitInput, document.createTextNode(" show the whole picture"));
            const zoomLabel = el("label", "sh-picker-radio");
            zoomLabel.append(document.createTextNode("zoom "));
            const zoom = el("input");
            zoom.type = "range"; zoom.min = "1"; zoom.max = "3"; zoom.step = "0.05"; zoom.value = "1";
            zoom.setAttribute("aria-label", "Zoom");
            zoomLabel.append(zoom);
            controls.append(fillLabel, fitLabel, zoomLabel, el("span", "sh-picker-note", "Drag the picture to move it."));

            // ----- upload panel
            const uploadPanel = addTab("upload", "upload");
            const drop = el("label", "sh-picker-drop");
            drop.append(el("strong", null, "Drop a picture here"), el("span", null, "or click to browse (PNG, JPG, WEBP, GIF)"));
            const fileInput = el("input");
            fileInput.type = "file"; fileInput.accept = "image/*"; fileInput.hidden = true;
            drop.append(fileInput);
            uploadPanel.append(drop);

            // ----- project panel
            if (typeof opts.images === "function") {
                const projectPanel = addTab("project", "from this project");
                const grid = el("div", "sh-picker-grid");
                projectPanel.append(grid);
                let loaded = false;
                tabButtons.project.addEventListener("click", function () {
                    if (loaded) return;
                    loaded = true;
                    grid.replaceChildren(el("p", "sh-picker-note", "Looking for pictures in the folder\u2026"));
                    Promise.resolve(opts.images()).then(function (items) {
                        if (!items.length) {
                            grid.replaceChildren(el("p", "sh-picker-note",
                                "No pictures in the project folder yet. Upload some (for example into figures) and they will show up here."));
                            return;
                        }
                        grid.replaceChildren();
                        items.forEach(function (item) {
                            const cell = el("button", "sh-picker-thumb");
                            cell.type = "button";
                            const img = el("img");
                            img.src = item.url; img.alt = ""; img.loading = "lazy";
                            cell.append(img, el("span", null, item.label));
                            cell.addEventListener("click", function () {
                                grid.querySelectorAll(".sh-picker-thumb").forEach(function (c) { c.classList.remove("is-selected"); });
                                cell.classList.add("is-selected");
                                useImage(item.url, null);
                            });
                            grid.append(cell);
                        });
                    }).catch(function () {
                        loaded = false;
                        grid.replaceChildren(el("p", "sh-picker-note", "Could not list the project folder."));
                    });
                });
            }

            // ----- generate panel
            const generatePanel = addTab("generate", "generate");
            const styleGrid = el("div", "sh-picker-grid sh-picker-styles");
            const styleButtons = [];
            PALETTES.forEach(function (pal, index) {
                const button = el("button", "sh-picker-thumb");
                button.type = "button";
                button.title = pal.name;
                const canvas = el("canvas");
                canvas.width = 240; canvas.height = 126;
                button.append(canvas, el("span", null, pal.name));
                button.addEventListener("click", function () {
                    generated.index = index;
                    useGenerated();
                });
                styleGrid.append(button);
                styleButtons.push({ button: button, canvas: canvas });
            });
            const genOptions = el("div", "sh-picker-controls");
            const titleLabel = el("label", "sh-picker-radio");
            const titleToggle = el("input");
            titleToggle.type = "checkbox";
            titleLabel.append(titleToggle, document.createTextNode(" write the title on it"));
            const shuffle = el("button", "sh-btn", "shuffle pattern");
            shuffle.type = "button";
            genOptions.append(titleLabel, shuffle);
            generatePanel.append(styleGrid, genOptions);

            function drawStyleThumbs() {
                styleButtons.forEach(function (item, index) {
                    drawGenerated(item.canvas.getContext("2d"), 240, 126,
                        { index: index, seed: generated.seed, title: generated.withTitle ? title : "" });
                    item.button.classList.toggle("is-selected", source && source.kind === "generated" && index === generated.index);
                });
            }

            // footer
            const foot = el("div", "sh-dialog-foot");
            const cancel = el("button", "sh-btn", "cancel");
            cancel.type = "button";
            const use = el("button", "sh-btn sh-btn-primary", "use this picture");
            use.type = "button";
            use.disabled = true;
            foot.append(cancel, use);

            const body = el("div", "sh-dialog-body");
            const left = el("div", "sh-picker-left");
            left.append(tabs, ...Object.keys(panels).map(function (k) { return panels[k]; }));
            const right = el("div", "sh-picker-right");
            right.append(preview, previewNote, error, controls);
            body.append(left, right);

            dialog.append(head, tips, body, foot);

            // ----- drawing
            function render() {
                const ctx = preview.getContext("2d");
                const w = preview.width;
                const h = preview.height;
                ctx.clearRect(0, 0, w, h);
                if (!source) {
                    ctx.fillStyle = "#e4e6eb";
                    ctx.fillRect(0, 0, w, h);
                    return;
                }
                if (source.kind === "generated") {
                    drawGenerated(ctx, w, h, { index: generated.index, seed: generated.seed, title: generated.withTitle ? title : "" });
                } else {
                    paintImage(ctx, w, h, source);
                }
            }

            function paintImage(ctx, w, h, src) {
                ctx.fillStyle = "#e4e6eb";
                ctx.fillRect(0, 0, w, h);
                const p = place(w, h, src.img.naturalWidth, src.img.naturalHeight, src.view);
                ctx.drawImage(src.img, p.dx, p.dy, p.dw, p.dh);
            }

            function showError(text) {
                error.textContent = text || "";
                error.hidden = !text;
            }

            // `owned` is the object URL to free later when `url` was made from a local file, otherwise null.
            function useImage(url, owned) {
                showError("");
                loadImage(url).then(function (img) {
                    if (objectUrl && objectUrl !== owned) URL.revokeObjectURL(objectUrl);
                    objectUrl = owned;
                    source = { kind: "image", img: img, view: { mode: "fill", zoom: 1, ox: 0, oy: 0 } };
                    fillInput.checked = true;
                    zoom.value = "1";
                    controls.hidden = false;
                    previewNote.textContent = "";
                    use.disabled = false;
                    render();
                }).catch(function (e) {
                    if (owned) URL.revokeObjectURL(owned);
                    showError(e.message);
                });
            }

            function useGenerated() {
                showError("");
                source = { kind: "generated" };
                controls.hidden = true;
                previewNote.textContent = "";
                use.disabled = false;
                titleToggle.checked = generated.withTitle;
                drawStyleThumbs();
                render();
            }

            function useFile(file) {
                if (!file) return;
                if (file.size > MAX_SOURCE_BYTES) {
                    showError("That picture is larger than 25 MB. Pick a smaller one.");
                    return;
                }
                const url = URL.createObjectURL(file);
                useImage(url, url);
            }

            // ----- events
            fileInput.addEventListener("change", function () {
                const file = fileInput.files[0];
                fileInput.value = "";
                useFile(file);
            });
            ["dragenter", "dragover"].forEach(function (name) {
                drop.addEventListener(name, function (event) { event.preventDefault(); drop.classList.add("is-over"); });
            });
            ["dragleave", "drop"].forEach(function (name) {
                drop.addEventListener(name, function (event) { event.preventDefault(); drop.classList.remove("is-over"); });
            });
            drop.addEventListener("drop", function (event) {
                useFile(event.dataTransfer && event.dataTransfer.files[0]);
            });

            [fillInput, fitInput].forEach(function (input) {
                input.addEventListener("change", function () {
                    if (!source || source.kind !== "image") return;
                    source.view.mode = input.value;
                    source.view.ox = 0; source.view.oy = 0;
                    render();
                });
            });
            zoom.addEventListener("input", function () {
                if (!source || source.kind !== "image") return;
                source.view.zoom = Number(zoom.value);
                render();
            });

            titleToggle.addEventListener("change", function () {
                generated.withTitle = titleToggle.checked;
                drawStyleThumbs();
                render();
            });
            shuffle.addEventListener("click", function () {
                generated.seed = (generated.seed + 1013904223) >>> 0;
                useGenerated();
            });

            // drag to move the picture
            let drag = null;
            preview.addEventListener("pointerdown", function (event) {
                if (!source || source.kind !== "image") return;
                drag = { x: event.clientX, y: event.clientY };
                preview.setPointerCapture(event.pointerId);
                preview.classList.add("is-dragging");
            });
            preview.addEventListener("pointermove", function (event) {
                if (!drag || !source) return;
                const rect = preview.getBoundingClientRect();
                const view = source.view;
                view.ox += (event.clientX - drag.x) / rect.width;
                view.oy += (event.clientY - drag.y) / rect.height;
                drag = { x: event.clientX, y: event.clientY };

                // write back the clamped position so the picture cannot be dragged out of reach
                const w = preview.width;
                const h = preview.height;
                const p = place(w, h, source.img.naturalWidth, source.img.naturalHeight, view);
                view.ox = (p.dx - (w - p.dw) / 2) / w;
                view.oy = (p.dy - (h - p.dh) / 2) / h;
                render();
            });
            ["pointerup", "pointercancel"].forEach(function (name) {
                preview.addEventListener(name, function () { drag = null; preview.classList.remove("is-dragging"); });
            });

            use.addEventListener("click", function () {
                if (!source) return;
                const out = document.createElement("canvas");
                out.width = W;
                out.height = H;
                const ctx = out.getContext("2d");
                if (source.kind === "generated") {
                    drawGenerated(ctx, W, H, { index: generated.index, seed: generated.seed, title: generated.withTitle ? title : "" });
                } else {
                    paintImage(ctx, W, H, source);
                }
                use.disabled = true;
                out.toBlob(function (blob) {
                    if (!blob) {
                        use.disabled = false;
                        showError("The picture could not be prepared. Try another one.");
                        return;
                    }
                    picked = blob;
                    dialog.close();
                }, "image/jpeg", 0.88);
            });

            function cancelDialog() { dialog.close(); }
            cancel.addEventListener("click", cancelDialog);
            closeX.addEventListener("click", cancelDialog);
            dialog.addEventListener("click", function (event) {
                if (event.target === dialog) cancelDialog(); // a click on the backdrop
            });
            dialog.addEventListener("close", function () {
                if (objectUrl) URL.revokeObjectURL(objectUrl);
                dialog.remove();
                resolve(picked);
            });

            document.body.append(dialog);
            selectTab("upload");
            drawStyleThumbs();
            render();
            dialog.showModal();
        });
    }

    window.ShCover = { choose: choose, place: place, drawGenerated: drawGenerated, PALETTES: PALETTES };
})();
