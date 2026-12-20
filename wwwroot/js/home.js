// Page script, loaded from the matching view in Views/ (see the <script> tag at its bottom).
// Switches between the home, friends, notifications and settings views and loads their data as JSON.
// Also drives the friend buttons: add / accept / decline / cancel / remove (a removal has to be confirmed
// by the other account, from its notifications).
// Settings edits the profile: text fields (JSON) and the profile picture (cropped square in the browser, then uploaded).
// Everything from the server is written with textContent, never innerHTML.
(function () {
    "use strict";

    const VIEWS = ["home", "friends", "notifications", "settings"];
    const TITLES = { home: "Home", friends: "Friends", notifications: "Notifications", settings: "Settings" };

    const config = document.body.dataset;
    const feedUrl = config.feedUrl;
    const peopleUrl = config.peopleUrl;
    const loginUrl = config.loginUrl;
    const relationsUrl = config.relationsUrl;
    const actUrl = config.actUrl;
    const profileUrl = config.profileUrl;
    const profileSaveUrl = config.profileSaveUrl;
    const avatarUploadUrl = config.avatarUploadUrl;
    const avatarRemoveUrl = config.avatarRemoveUrl;

    const views = {};
    VIEWS.forEach(function (name) {
        views[name] = document.getElementById("view-" + name);
    });
    const navLinks = document.querySelectorAll("[data-nav]");

    const feedBody = document.getElementById("feed-body");
    const peopleBody = document.getElementById("people-body");
    const homeSearchForm = document.getElementById("home-search-form");
    const homeSearchInput = document.getElementById("home-search");
    const friendSearchForm = document.getElementById("friend-search-form");
    const friendSearchInput = document.getElementById("friend-search");
    const requestsBody = document.getElementById("requests-body");
    const friendsBody = document.getElementById("friends-body");
    const notificationsBody = document.getElementById("notifications-body");
    const badge = document.getElementById("notification-badge");
    const toast = document.getElementById("sh-toast");
    const tokenInput = document.querySelector('input[name="__RequestVerificationToken"]');

    const topbarAvatar = document.getElementById("topbar-avatar");
    const settingsAvatar = document.getElementById("settings-avatar");
    const profileStatus = document.getElementById("profile-status");
    const profileBody = document.getElementById("profile-body");
    const profileForm = document.getElementById("profile-form");
    const profileSave = document.getElementById("profile-save");
    const pictureInput = document.getElementById("picture-input");
    const pictureChoose = document.getElementById("picture-choose");
    const pictureRemove = document.getElementById("picture-remove");
    const bioInput = document.getElementById("profile-bio");
    const bioCount = document.getElementById("bio-count");

    // ---------- helpers ----------

    function el(tag, className, text) {
        const node = document.createElement(tag);
        if (className) node.className = className;
        if (text !== undefined && text !== null) node.textContent = text;
        return node;
    }

    function initial(name) {
        return name && name.trim() ? name.trim().charAt(0).toUpperCase() : "?";
    }

    // Same-origin links to profile pictures only.
    function avatarSource(value) {
        try {
            const url = new URL(value, window.location.origin);
            return url.origin === window.location.origin && url.pathname.indexOf("/Profile/Avatar/") === 0
                ? url.pathname + url.search
                : null;
        } catch (e) {
            return null;
        }
    }

    // Shows the profile picture over the initial letter. The letter stays when there is no picture or it fails to load.
    function setPicture(node, url) {
        const old = node.querySelector(".sh-avatar-img");
        if (old) old.remove();
        node.classList.remove("has-picture");

        const source = url ? avatarSource(url) : null;
        if (!source) return;

        const img = el("img", "sh-avatar-img");
        img.alt = "";
        img.decoding = "async";
        img.addEventListener("load", function () { node.classList.add("has-picture"); });
        img.addEventListener("error", function () { img.remove(); });
        img.src = source;
        node.append(img);
    }

    function avatar(name, small, url) {
        const node = el("span", small ? "sh-avatar sh-avatar-sm" : "sh-avatar", initial(name));
        node.setAttribute("aria-hidden", "true");
        setPicture(node, url);
        return node;
    }

    // Only ever link to http(s) addresses.
    function safeUrl(value) {
        try {
            const url = new URL(value);
            return url.protocol === "http:" || url.protocol === "https:" ? url.href : null;
        } catch (e) {
            return null;
        }
    }

    // Same-origin links to the app's own project files only (PDF, cover picture).
    function localUrl(value) {
        try {
            const url = new URL(value, window.location.origin);
            return url.origin === window.location.origin && url.pathname.indexOf("/Projects/Asset/") === 0
                ? url.pathname + url.search
                : null;
        } catch (e) {
            return null;
        }
    }

    function message(text) {
        return el("p", "sh-empty", text);
    }

    function failure(text, retry) {
        const box = el("div", "sh-empty");
        box.append(el("p", null, text));
        const button = el("button", "sh-retry", "try again");
        button.type = "button";
        button.addEventListener("click", retry);
        box.append(button);
        return box;
    }

    async function getJson(url) {
        // X-Requested-With tells the server this is a script, so a lost session answers 401 (not a login page).
        const response = await fetch(url, {
            headers: { "X-Requested-With": "fetch", "Accept": "application/json" },
            credentials: "same-origin",
            cache: "no-store"
        });

        if (response.status === 401) {
            window.location.href = loginUrl;
            throw new Error("signed out");
        }
        if (!response.ok) {
            throw new Error("HTTP " + response.status);
        }
        return response.json();
    }

    // ---------- home: publications ----------

    function renderFeed(items) {
        if (!items.length) {
            feedBody.replaceChildren(message("No publications yet."));
            return;
        }

        const list = el("ul", "sh-list");
        items.forEach(function (item) {
            const card = el("li", "sh-card sh-pub");

            const head = el("div", "sh-pub-head");
            head.append(avatar(item.author, true, item.avatarUrl), el("span", "sh-pub-author", item.author || "Unknown author"));
            card.append(head);

            card.append(el("p", "sh-pub-body",
                item.title && item.title.trim() ? item.title : "Untitled publication"));

            if (item.topic && item.topic.trim()) {
                card.append(el("span", "sh-pub-topic", item.topic));
            }
            if (item.description && item.description.trim()) {
                card.append(el("p", "sh-pub-desc", item.description));
            }

            const coverUrl = item.coverUrl ? localUrl(item.coverUrl) : null;
            if (coverUrl) {
                const cover = el("img", "sh-pub-cover");
                cover.src = coverUrl;
                cover.alt = "";
                cover.loading = "lazy";
                card.append(cover);
            }

            const pdfUrl = item.pdfUrl ? localUrl(item.pdfUrl) : null;
            if (pdfUrl) {
                const pdfLink = el("a", "sh-pub-link", "Read PDF");
                pdfLink.href = pdfUrl;
                pdfLink.target = "_blank";
                pdfLink.rel = "noopener noreferrer";
                card.append(pdfLink);
            }

            const url = item.folderUrl ? safeUrl(item.folderUrl) : null;
            if (url) {
                const link = el("a", "sh-pub-link", "Open online folder");
                link.href = url;
                link.target = "_blank";
                link.rel = "noopener noreferrer";
                card.append(link);
            } else if (!pdfUrl && item.folder && item.folder.trim()) {
                card.append(el("span", "sh-pub-folder", "Folder: " + item.folder));
            }

            list.append(card);
        });
        feedBody.replaceChildren(list);
    }

    let feedLoaded = false;

    async function loadFeed() {
        feedLoaded = true;
        feedBody.replaceChildren(message("Loading\u2026"));
        try {
            renderFeed(await getJson(feedUrl));
        } catch (e) {
            if (e.message === "signed out") return;
            feedLoaded = false;
            feedBody.replaceChildren(failure("Could not load publications.", loadFeed));
        }
    }

    // ---------- friends: people search ----------

    let lastPeople = null;
    let lastQuery = "";

    function renderPeople(people, query) {
        lastPeople = people;
        lastQuery = query;

        if (!people.length) {
            peopleBody.replaceChildren(message(query
                ? "No one matches \u201C" + query + "\u201D."
                : "No other users yet."));
            return;
        }

        const list = el("ul", "sh-list");
        people.forEach(function (person) {
            const row = el("li", "sh-card sh-person");
            row.append(avatar(person.username, false, person.avatarUrl), el("span", "sh-person-name", person.username));
            row.append(friendActions(person.id, false));
            list.append(row);
        });
        peopleBody.replaceChildren(list);
    }

    let peopleLoaded = false;
    let peopleRequest = 0;

    async function loadPeople(query) {
        peopleLoaded = true;
        const request = ++peopleRequest; // a slower, older search must not overwrite a newer one
        peopleBody.replaceChildren(message("Searching\u2026"));
        try {
            const people = await getJson(peopleUrl + "?q=" + encodeURIComponent(query));
            if (request === peopleRequest) renderPeople(people, query);
        } catch (e) {
            if (e.message === "signed out" || request !== peopleRequest) return;
            peopleLoaded = false;
            peopleBody.replaceChildren(failure("Could not load people.", function () {
                loadPeople(query);
            }));
        }
    }

    // ---------- friends: relations, requests, notifications ----------

    // What each relation looks like, and what the user can do from it.
    //   tag     short status text
    //   buttons [action sent to the server, label, red?]
    const RELATIONS = {
        "none": { tag: null, buttons: [["send", "add friend"]] },
        "friends": { tag: "friends", buttons: [["remove", "remove", true]] },
        "request-sent": { tag: "request sent", buttons: [["cancel", "cancel"]] },
        "request-received": { tag: "wants to be friends", buttons: [["accept", "accept"], ["decline", "decline", true]] },
        "removal-sent": { tag: "removal awaiting confirmation", buttons: [["cancel-remove", "cancel"]] },
        "removal-received": { tag: "wants to remove you", buttons: [["confirm-remove", "confirm", true], ["refuse-remove", "refuse"]] }
    };

    const FRIEND_RELATIONS = ["friends", "removal-sent", "removal-received"];

    let relations = new Map();     // user id -> { id, username, relation }
    let relationsReady = false;    // at least one successful load
    let relationsFailed = false;   // the last load failed (for example Neo4j is down)
    let relationsRequest = 0;

    function relationOf(id) {
        const person = relations.get(id);
        return person ? person.relation : "none";
    }

    function withRelation(relation) {
        return Array.from(relations.values()).filter(function (person) {
            return relation.indexOf(person.relation) >= 0;
        });
    }

    // Errors by default (red border); pass true for a confirmation (green border).
    function notify(text, ok) {
        toast.textContent = text;
        toast.classList.toggle("is-ok", !!ok);
        toast.hidden = false;
        window.clearTimeout(notify.timer);
        notify.timer = window.setTimeout(function () { toast.hidden = true; }, 6000);
    }

    // The buttons of one person, according to how we stand with them.
    function friendActions(id, withoutTag) {
        const box = el("span", "sh-actions");

        if (relationsFailed) {
            box.append(el("span", "sh-tag", "unavailable"));
            return box;
        }
        if (!relationsReady) {
            return box;
        }

        const ui = RELATIONS[relationOf(id)];
        if (ui.tag && !withoutTag) {
            box.append(el("span", "sh-tag", ui.tag));
        }
        ui.buttons.forEach(function (definition) {
            const button = el("button", definition[2] ? "sh-btn sh-btn-danger" : "sh-btn", definition[1]);
            button.type = "button";
            button.addEventListener("click", function () {
                act(definition[0], id, box);
            });
            box.append(button);
        });
        return box;
    }

    async function act(action, userId, box) {
        box.querySelectorAll("button").forEach(function (button) { button.disabled = true; });

        try {
            const response = await fetch(actUrl, {
                method: "POST",
                headers: {
                    "Content-Type": "application/json",
                    "Accept": "application/json",
                    "X-Requested-With": "fetch",
                    "RequestVerificationToken": tokenInput ? tokenInput.value : ""
                },
                credentials: "same-origin",
                body: JSON.stringify({ action: action, userId: userId })
            });

            if (response.status === 401) {
                window.location.href = loginUrl;
                return;
            }
            if (!response.ok) {
                let text = "Something went wrong. Please try again.";
                try {
                    const body = await response.json();
                    if (body && body.error) text = body.error;
                } catch (e) { /* keep the default text */ }
                notify(text);
            }
        } catch (e) {
            notify("Could not reach the server.");
        }

        // Whatever happened, show what the server now says.
        await loadRelations();
    }

    function personRow(person, text) {
        const row = el("li", "sh-card sh-person");
        row.append(avatar(person.username, false, person.avatarUrl), el("span", "sh-person-name", person.username));
        if (text) row.append(el("span", "sh-notice-text", text));
        row.append(friendActions(person.id, !!text));
        return row;
    }

    function renderInto(body, people, emptyText, noticeFor) {
        if (relationsFailed) {
            body.replaceChildren(failure("Could not load friends.", loadRelations));
            return;
        }
        if (!relationsReady) {
            body.replaceChildren(message("Loading\u2026"));
            return;
        }
        if (!people.length) {
            body.replaceChildren(message(emptyText));
            return;
        }

        const list = el("ul", "sh-list");
        people.forEach(function (person) {
            list.append(personRow(person, noticeFor ? noticeFor(person) : null));
        });
        body.replaceChildren(list);
    }

    function renderFriendship() {
        // Notifications are the requests waiting for my answer.
        const notifications = withRelation(["request-received", "removal-received"]);
        badge.textContent = String(notifications.length);
        badge.hidden = notifications.length === 0;
        badge.setAttribute("aria-label", notifications.length + " pending");

        renderInto(requestsBody, withRelation(["request-received"]), "No friend requests.");
        renderInto(friendsBody, withRelation(FRIEND_RELATIONS), "No friends yet.");
        renderInto(notificationsBody, notifications, "No notifications.", function (person) {
            return person.relation === "request-received"
                ? "wants to be your friend."
                : "wants to remove you from their friends.";
        });

        if (lastPeople) renderPeople(lastPeople, lastQuery);
    }

    async function loadRelations() {
        const request = ++relationsRequest; // an older answer must not overwrite a newer one
        try {
            const list = await getJson(relationsUrl);
            if (request !== relationsRequest) return;
            relations = new Map(list.map(function (person) { return [person.id, person]; }));
            relationsReady = true;
            relationsFailed = false;
        } catch (e) {
            if (e.message === "signed out" || request !== relationsRequest) return;
            relationsFailed = true;
        }
        renderFriendship();
    }

    // ---------- settings: profile ----------

    const PICTURE_TYPES = ["image/png", "image/jpeg", "image/webp"];
    const MAX_PICTURE_BYTES = 3 * 1024 * 1024;
    const PICTURE_SIDE = 512;
    const TEXT_FIELDS = ["fullName", "institution", "researchField", "website", "bio"];

    const fields = {
        fullName: document.getElementById("profile-fullname"),
        institution: document.getElementById("profile-institution"),
        researchField: document.getElementById("profile-field"),
        website: document.getElementById("profile-website"),
        bio: bioInput
    };

    let profileLoaded = false;

    function showPicture(url) {
        setPicture(settingsAvatar, url);
        setPicture(topbarAvatar, url);
        pictureRemove.hidden = !(url && avatarSource(url));
    }

    function clearErrors() {
        TEXT_FIELDS.forEach(function (key) {
            const box = document.getElementById("error-" + key);
            box.hidden = true;
            box.textContent = "";
            fields[key].removeAttribute("aria-invalid");
            fields[key].removeAttribute("aria-describedby");
        });
    }

    function showFieldError(key, text) {
        const box = document.getElementById("error-" + key);
        if (!box || !fields[key]) {
            notify(text);
            return;
        }
        box.textContent = text;
        box.hidden = false;
        fields[key].setAttribute("aria-invalid", "true");
        fields[key].setAttribute("aria-describedby", box.id);
        fields[key].focus();
    }

    function updateBioCount() {
        bioCount.textContent = bioInput.value.length + " / " + bioInput.maxLength;
    }

    function fillProfile(profile) {
        TEXT_FIELDS.forEach(function (key) {
            fields[key].value = profile[key] || "";
        });
        updateBioCount();
        showPicture(profile.pictureUrl);
    }

    async function loadProfile() {
        profileLoaded = true;
        profileBody.hidden = true;
        profileStatus.hidden = false;
        profileStatus.replaceChildren(message("Loading\u2026"));
        try {
            fillProfile(await getJson(profileUrl));
            profileStatus.hidden = true;
            profileBody.hidden = false;
        } catch (e) {
            if (e.message === "signed out") return;
            profileLoaded = false;
            profileStatus.replaceChildren(failure("Could not load your profile.", loadProfile));
        }
    }

    // Sends a request with the anti-forgery token. Returns { ok, body } with the JSON answer (or {}).
    async function send(url, options) {
        const headers = Object.assign({
            "Accept": "application/json",
            "X-Requested-With": "fetch",
            "RequestVerificationToken": tokenInput ? tokenInput.value : ""
        }, options.headers || {});

        let response;
        try {
            response = await fetch(url, {
                method: "POST",
                headers: headers,
                credentials: "same-origin",
                body: options.body
            });
        } catch (e) {
            return { ok: false, body: { error: "Could not reach the server." } };
        }

        if (response.status === 401) {
            window.location.href = loginUrl;
            return { ok: false, body: {}, signedOut: true };
        }

        let body = {};
        try { body = await response.json(); } catch (e) { /* no JSON body */ }
        if (!response.ok && !body.error) body.error = "Something went wrong. Please try again.";
        return { ok: response.ok, body: body };
    }

    // Centre-crops the picture to a square and scales it down, so the upload is small and always square.
    // (Also drops camera metadata such as the GPS position, because the canvas starts from the pixels only.)
    function squarePicture(file) {
        return new Promise(function (resolve, reject) {
            const objectUrl = URL.createObjectURL(file);
            const img = new Image();

            img.onload = function () {
                URL.revokeObjectURL(objectUrl);
                const side = Math.min(img.naturalWidth, img.naturalHeight);
                if (!side) {
                    reject(new Error("empty"));
                    return;
                }
                const size = Math.min(PICTURE_SIDE, side);
                const canvas = document.createElement("canvas");
                canvas.width = size;
                canvas.height = size;
                canvas.getContext("2d").drawImage(
                    img,
                    (img.naturalWidth - side) / 2, (img.naturalHeight - side) / 2, side, side,
                    0, 0, size, size);

                // Photos stay JPEG; anything that may have transparency stays PNG.
                const jpeg = file.type === "image/jpeg";
                canvas.toBlob(function (blob) {
                    if (blob) {
                        resolve({ blob: blob, name: jpeg ? "avatar.jpg" : "avatar.png" });
                    } else {
                        reject(new Error("encode"));
                    }
                }, jpeg ? "image/jpeg" : "image/png", 0.92);
            };
            img.onerror = function () {
                URL.revokeObjectURL(objectUrl);
                reject(new Error("decode"));
            };
            img.src = objectUrl;
        });
    }

    async function uploadPicture(file) {
        if (PICTURE_TYPES.indexOf(file.type) < 0) {
            notify("Use a PNG, JPG or WEBP picture.");
            return;
        }
        if (file.size > MAX_PICTURE_BYTES) {
            notify("Pictures are limited to 3 MB.");
            return;
        }

        pictureChoose.disabled = true;
        pictureRemove.disabled = true;
        try {
            let cropped;
            try {
                cropped = await squarePicture(file);
            } catch (e) {
                notify("That file could not be read as a picture.");
                return;
            }

            const form = new FormData();
            form.append("file", cropped.blob, cropped.name);

            const result = await send(avatarUploadUrl, { body: form });
            if (result.signedOut) return;
            if (!result.ok) {
                notify(result.body.error);
                return;
            }
            showPicture(result.body.pictureUrl);
            notify("Profile picture updated.", true);
        } finally {
            pictureChoose.disabled = false;
            pictureRemove.disabled = false;
        }
    }

    async function removePicture() {
        pictureChoose.disabled = true;
        pictureRemove.disabled = true;
        try {
            const result = await send(avatarRemoveUrl, {});
            if (result.signedOut) return;
            if (!result.ok) {
                notify(result.body.error);
                return;
            }
            showPicture(null);
            notify("Profile picture removed.", true);
        } finally {
            pictureChoose.disabled = false;
            pictureRemove.disabled = false;
        }
    }

    async function saveProfile() {
        clearErrors();
        profileSave.disabled = true;
        try {
            const payload = {};
            TEXT_FIELDS.forEach(function (key) { payload[key] = fields[key].value; });

            const result = await send(profileSaveUrl, {
                headers: { "Content-Type": "application/json" },
                body: JSON.stringify(payload)
            });
            if (result.signedOut) return;

            if (!result.ok) {
                if (result.body.field) {
                    showFieldError(result.body.field, result.body.error);
                } else {
                    notify(result.body.error);
                }
                return;
            }

            // Show what the server kept (trimmed text, a website with https:// added).
            fillProfile(result.body);
            notify("Profile saved.", true);
        } finally {
            profileSave.disabled = false;
        }
    }

    pictureChoose.addEventListener("click", function () { pictureInput.click(); });
    pictureRemove.addEventListener("click", removePicture);
    pictureInput.addEventListener("change", function () {
        const file = pictureInput.files && pictureInput.files[0];
        pictureInput.value = ""; // so choosing the same file again still fires "change"
        if (file) uploadPicture(file);
    });
    bioInput.addEventListener("input", updateBioCount);
    profileForm.addEventListener("submit", function (e) {
        e.preventDefault();
        saveProfile();
    });

    // My picture in the top bar (the server puts its address in data-avatar-url).
    setPicture(topbarAvatar, topbarAvatar.dataset.avatarUrl);

    // ---------- switching views ----------

    function currentView() {
        const wanted = window.location.hash.replace(/^#/, "");
        return VIEWS.indexOf(wanted) >= 0 ? wanted : "home";
    }

    function show(view) {
        VIEWS.forEach(function (name) {
            views[name].hidden = name !== view;
        });

        navLinks.forEach(function (link) {
            const active = link.dataset.nav === view;
            if (link.classList.contains("sh-nav-item")) {
                link.classList.toggle("is-active", active);
            }
            if (active) {
                link.setAttribute("aria-current", "page");
            } else {
                link.removeAttribute("aria-current");
            }
        });

        document.title = TITLES[view] + " - scienthub";

        if (view === "home" && !feedLoaded) loadFeed();
        if (view === "friends" && !peopleLoaded) loadPeople(friendSearchInput.value.trim());
        if (view === "friends" || view === "notifications") loadRelations();
        if (view === "settings" && !profileLoaded) loadProfile();
    }

    window.addEventListener("hashchange", function () {
        show(currentView());
    });

    // ---------- forms ----------

    friendSearchForm.addEventListener("submit", function (e) {
        e.preventDefault();
        loadPeople(friendSearchInput.value.trim());
    });

    // The home search box opens the friends view with the results, without reloading the page.
    homeSearchForm.addEventListener("submit", function (e) {
        e.preventDefault();
        const query = homeSearchInput.value.trim();
        friendSearchInput.value = query;
        loadPeople(query);
        if (window.location.hash === "#friends") {
            show("friends");
        } else {
            window.location.hash = "friends";
        }
    });

    show(currentView());
    loadRelations();

    // Keep the notification badge current: every 30 s while the tab is visible, and when it comes back.
    window.setInterval(function () {
        if (!document.hidden) loadRelations();
    }, 30000);
    document.addEventListener("visibilitychange", function () {
        if (!document.hidden) loadRelations();
    });
})();
