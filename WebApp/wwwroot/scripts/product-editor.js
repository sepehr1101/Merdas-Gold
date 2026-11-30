document.addEventListener("submit", async event => {
    const form = event.target;
    if (!(form instanceof HTMLFormElement) || !form.hasAttribute("data-product-editor")) return;
    event.preventDefault();
    if (form.getAttribute("aria-busy") === "true") return;

    const banner = form.querySelector("[data-product-message]");
    for (const note of form.querySelectorAll("[data-product-field-error]")) note.remove();
    for (const field of form.querySelectorAll("[aria-errormessage^='product-error-']")) {
        field.removeAttribute("aria-errormessage");
        field.removeAttribute("aria-invalid");
    }
    banner.hidden = true;

    const showErrors = (message, errors = {}) => {
        const hiddenErrors = [];
        let firstField;
        for (const [name, detail] of Object.entries(errors)) {
            const field = form.elements.namedItem(name);
            if (!(field instanceof HTMLElement) || field.closest("[hidden]")) {
                hiddenErrors.push(detail);
                continue;
            }
            const note = document.createElement("small");
            note.id = "product-error-" + name;
            note.setAttribute("data-product-field-error", "");
            note.textContent = detail;
            field.after(note);
            field.setAttribute("aria-invalid", "true");
            field.setAttribute("aria-errormessage", note.id);
            firstField ??= field;
        }
        banner.textContent = [message, ...hiddenErrors].join(" ");
        banner.hidden = false;
        (firstField ?? banner).focus();
    };

    const numericErrors = {};
    for (const field of form.querySelectorAll('input[type="number"]')) {
        if (field.validity.badInput || field.validity.stepMismatch) {
            numericErrors[field.name] = `مقدار «${field.closest("label")?.querySelector("span")?.textContent ?? field.name}» معتبر نیست.`;
        }
    }
    if (Object.keys(numericErrors).length > 0) {
        showErrors("مقادیر عددی مشخص‌شده را بررسی کنید.", numericErrors);
        return;
    }

    form.setAttribute("aria-busy", "true");
    const submitter = event.submitter;
    const payload = new FormData(form, submitter);
    if (submitter) submitter.disabled = true;
    try {
        const response = await fetch(form.action, {
            method: "POST",
            headers: { "X-Product-Editor": "1" },
            body: payload
        });
        if (!response.headers.get("content-type")?.includes("application/json")) {
            showErrors("ذخیره کالا انجام نشد. اتصال و وضعیت ورود را بررسی کنید.");
            return;
        }
        const result = await response.json();
        if (response.ok && result.redirect) {
            window.location.assign(result.redirect);
            return;
        }
        showErrors(result.message ?? "ذخیره کالا انجام نشد.", result.errors);
    } catch {
        showErrors("ارتباط برای ذخیره کالا برقرار نشد. اطلاعات فرم برای تلاش دوباره حفظ شده است.");
    } finally {
        form.removeAttribute("aria-busy");
        if (submitter) submitter.disabled = false;
    }
});
