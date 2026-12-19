// Collocated with Views/Home/Index.cshtml
// Switches between the home, friends and notifications views and loads their data as JSON.
// Everything from the server is written with textContent, never innerHTML.
(function () {
    "use strict";

    const VIEWS = ["home", "friends", "notifications"];
    const TITLES = { home: "Home", friends: "Friends", notifications: "Notifications" };

    const config = document.body.dataset;
    const feedUrl = config.feedUrl;
    const peopleUrl = config.peopleUrl;
    const loginUrl = config.loginUrl;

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

    function avatar(name, small) {
        const node = el("span", small ? "sh-avatar sh-avatar-sm" : "sh-avatar", initial(name));
        node.setAttribute("aria-hidden", "true");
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
            head.append(avatar(item.author, true), el("span", "sh-pub-author", item.author || "Unknown author"));
            card.append(head);

            card.append(el("p", "sh-pub-body",
                item.title && item.title.trim() ? item.title : "Untitled publication"));

            const url = item.folderUrl ? safeUrl(item.folderUrl) : null;
            if (url) {
                const link = el("a", "sh-pub-link", "Open online folder");
                link.href = url;
                link.target = "_blank";
                link.rel = "noopener noreferrer";
                card.append(link);
            } else if (item.folder && item.folder.trim()) {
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

    function renderPeople(people, query) {
        if (!people.length) {
            peopleBody.replaceChildren(message(query
                ? "No one matches \u201C" + query + "\u201D."
                : "No other users yet."));
            return;
        }

        const list = el("ul", "sh-list");
        people.forEach(function (person) {
            const row = el("li", "sh-card sh-person");
            row.append(avatar(person.username, false), el("span", "sh-person-name", person.username));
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
})();
