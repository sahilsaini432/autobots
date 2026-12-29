document.addEventListener("toggle", (event) => {
    const popover = event.target;
    if (popover instanceof HTMLDetailsElement && event.newState === "closed") {
        for (const list of popover.querySelectorAll("[data-skill-bots] [popover]:popover-open")) list.hidePopover();
        return;
    }
    if (!(popover instanceof HTMLElement) || !popover.closest("[data-skill-bots]") || event.newState !== "open") return;
    popover.querySelector("[data-skill-search]")?.focus();
}, true);

document.addEventListener("input", (event) => {
    const search = event.target;
    if (!(search instanceof HTMLInputElement) || !search.matches("[data-skill-search]")) return;
    const popover = search.closest("[popover]");
    const query = search.value.trim().toLocaleLowerCase();
    let visible = 0;
    for (const form of popover.querySelectorAll("[data-skill-bot]")) {
        form.hidden = !form.querySelector(".picker-option-text").textContent.toLocaleLowerCase().includes(query);
        if (!form.hidden) visible++;
    }
    popover.querySelector("[data-skill-empty]").hidden = visible > 0;
});

document.addEventListener("change", async (event) => {
    const input = event.target;
    if (!(input instanceof HTMLInputElement) || !input.matches("[data-skill-bot] input[type=checkbox]")) return;
    const form = input.form;
    const error = form.closest("[data-skill-bots]").querySelector("[data-skill-error]");
    const data = new FormData(form);
    input.disabled = true;
    error.hidden = true;
    try {
        const response = await fetch(form.action, {
            method: "POST",
            body: data,
            headers: { "X-Requested-With": "XMLHttpRequest" }
        });
        if (!response.ok) {
            const result = await response.json().catch(() => null);
            throw new Error(result?.error || "Could not update bot access. Try again.");
        }
    } catch (failure) {
        input.checked = !input.checked;
        error.textContent = failure.message || "Could not update bot access. Try again.";
        error.hidden = false;
    } finally {
        input.disabled = false;
    }
});
