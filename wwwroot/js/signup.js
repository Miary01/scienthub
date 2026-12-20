// Page script, loaded from the matching view in Views/ (see the <script> tag at its bottom).
(function () {
    "use strict";

    const form = document.getElementById("signupForm");
    if (!form) return; // success state: no form rendered

    const username = form.querySelector("[name='Username']");
    const password = form.querySelector("[name='Password']");
    const confirm = form.querySelector("[name='ConfirmPassword']");

    // Keep these rules in sync with Models/SignupViewModel.cs
    const USERNAME_PATTERN = /^[A-Za-z0-9._-]+$/;

    function setError(input, message) {
        const error = input.closest(".form-row").nextElementSibling;
        input.classList.toggle("input-invalid", !!message);
        if (error && error.classList.contains("field-error")) {
            error.textContent = message;
        }
    }

    function usernameError() {
        const v = username.value;
        if (!v.trim()) return "Username is required.";
        if (v.length < 3 || v.length > 32) return "Username must be 3-32 characters.";
        if (!USERNAME_PATTERN.test(v)) return "Use letters, numbers, dot, underscore or dash.";
        return "";
    }

    function passwordError() {
        const v = password.value;
        if (!v) return "Password is required.";
        if (v.length < 8 || v.length > 100) return "Password must be 8-100 characters.";
        return "";
    }

    function confirmError() {
        if (!confirm.value) return "Please confirm your password.";
        if (confirm.value !== password.value) return "Passwords do not match.";
        return "";
    }

    function validate() {
        const checks = [
            [username, usernameError()],
            [password, passwordError()],
            [confirm, confirmError()]
        ];
        let valid = true;
        checks.forEach(function (c) {
            setError(c[0], c[1]);
            if (c[1]) valid = false;
        });
        return valid;
    }

    form.addEventListener("submit", function (e) {
        if (!validate()) {
            e.preventDefault();
        }
    });

    // Clear an error as soon as the field becomes valid.
    username.addEventListener("input", function () {
        if (!usernameError()) setError(username, "");
    });
    password.addEventListener("input", function () {
        if (!passwordError()) setError(password, "");
        // the confirm field's "match" error may change when the password changes
        if (confirm.value && !confirmError()) setError(confirm, "");
    });
    confirm.addEventListener("input", function () {
        if (!confirmError()) setError(confirm, "");
    });
})();
