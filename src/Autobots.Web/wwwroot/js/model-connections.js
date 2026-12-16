// Fills the model field of a form with the models that its connection offers. The list loads
// when the field gets focus, once for each connection. Without a list the field stays free text.
(() => {
  const loaded = new Map();

  const connectionOf = (form) => {
    if (form.dataset.source) return form.dataset.source;
    const value = form.querySelector("[data-picker-value]")?.value ?? "";
    return /^[0-9a-f-]{36}$/i.test(value) ? value : "";
  };

  const load = async (form) => {
    const id = connectionOf(form);
    const datalist = form.querySelector("datalist");
    if (!id || !datalist) return;
    if (!loaded.has(id)) {
      loaded.set(id, fetch(`/settings/models/connections/${id}/models`, { headers: { Accept: "application/json" }, credentials: "same-origin" })
        .then((response) => (response.ok ? response.json() : { models: [] }))
        .catch(() => ({ models: [] })));
    }
    const result = await loaded.get(id);
    datalist.replaceChildren(...(result.models ?? []).map((model) => new Option(model)));
  };

  document.addEventListener("focusin", (event) => {
    const field = event.target;
    const form = field instanceof Element ? field.closest("[data-model-form]") : null;
    if (form && field.matches("input[name=modelId], input[name=defaultModelId]")) load(form);
  });

  // A new connection brings its default model, and its own list.
  document.addEventListener("change", (event) => {
    const input = event.target;
    const form = input instanceof Element ? input.closest("[data-model-form]") : null;
    if (!form || !input.matches("[data-picker-value]")) return;
    const field = form.querySelector("input[name=modelId]");
    if (field) field.value = JSON.parse(form.dataset.defaults ?? "{}")[input.value] ?? "";
    form.querySelector("datalist")?.replaceChildren();
  });
})();
