// Page script, loaded from the matching view in Views/ (see the <script> tag at its bottom).
(function () {
    "use strict";

    const form = document.getElementById("loginForm");
    if (!form) return;

    const username = form.querySelector("[name='Username']");
    const password = form.querySelector("[name='Password']");

    function setError(input, message) {
        const error = input.closest(".form-row").nextElementSibling;
        input.classList.toggle("input-invalid", !!message);
        if (error && error.classList.contains("field-error")) {
            error.textContent = message;
        }
    }

    function validate() {
        let valid = true;

        if (!username.value.trim()) {
            setError(username, "Username is required.");
            valid = false;
        } else {
            setError(username, "");
        }

        if (!password.value) {
            setError(password, "Password is required.");
            valid = false;
        } else {
            setError(password, "");
        }

        return valid;
    }

    form.addEventListener("submit", function (e) {
        if (!validate()) {
            e.preventDefault();
        }
    });

    [username, password].forEach(function (input) {
        input.addEventListener("input", function () {
            if (input.value) setError(input, "");
        });
    });
})();