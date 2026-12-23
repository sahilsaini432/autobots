// Fills the model picker of a form with the models that its connection offers. The list loads
// when the picker opens, once for each connection. The search text can always be the model.
(() => {
  const loaded = new Map();
  // Razor writes a data- attribute even when its value is null, so every picker has data-picker-source.
  // Only a picker with a source has a status line.
  const modelPicker = "[data-picker]:has([data-picker-status])";
  const connectionId = /^[0-9a-f-]{36}$/i;

  const connectionOf = (form) => {
    const value = form.querySelector(`[data-picker]:not(${modelPicker}) [data-picker-value]`)?.value ?? "";
    return connectionId.test(value) ? value : "";
  };

  const sourceOf = (picker) => {
    if (picker.dataset.pickerSource) return picker.dataset.pickerSource;
    const id = connectionOf(picker.closest("[data-model-form]"));
    return id ? `/settings/models/connections/${id}/models` : "";
  };

  const fetchModels = (url) => {
    if (!loaded.has(url)) {
      loaded.set(url, fetch(url, { headers: { Accept: "application/json" }, credentials: "same-origin" })
        .then((response) => (response.ok ? response.json() : { models: [], error: "Could not load the models." }))
        .catch(() => ({ models: [], error: "Could not load the models." })));
    }
    return loaded.get(url);
  };

  const row = (model, current) => {
    const option = document.createElement("li");
    option.setAttribute("role", "option");
    option.tabIndex = -1;
    option.className = "picker-option";
    option.dataset.value = model;
    option.dataset.label = model;
    option.dataset.search = model.toLowerCase();
    option.setAttribute("aria-selected", String(model === current));
    option.textContent = model;
    return option;
  };

  const fill = (picker, models) => {
    const current = picker.querySelector("[data-picker-value]").value;
    const list = picker.querySelector("[role=listbox]");
    for (const old of list.querySelectorAll("[role=option]:not([data-picker-custom])")) old.remove();
    const all = current && !models.includes(current) ? [current, ...models] : models;
    list.prepend(...all.map((model) => row(model, current)));
  };

  document.addEventListener("toggle", async (event) => {
    const picker = event.target instanceof HTMLElement && event.newState === "open" ? event.target.closest(modelPicker) : null;
    if (!picker?.closest("[data-model-form]")) return;
    const status = picker.querySelector("[data-picker-status]");
    const empty = picker.querySelector("[data-picker-empty]");
    const show = (text) => {
      status.textContent = text;
      status.hidden = !text;
    };
    const url = sourceOf(picker);
    if (!url) {
      if (empty) empty.hidden = true;
      show("Choose a provider first.");
      return;
    }
    if (picker.dataset.loaded === url) return;
    if (empty) empty.hidden = true;
    show("Loading models…");
    const result = await fetchModels(url);
    fill(picker, result.models ?? []);
    picker.dataset.loaded = url;
    show(result.error ?? ((result.models ?? []).length === 0 ? "No models found. Type a model name." : ""));
    // Apply the search text to the new rows.
    picker.querySelector("[data-picker-search]")?.dispatchEvent(new Event("input", { bubbles: true }));
  }, true);

  // A new connection brings its default model, and its own list. The model picker shows only while a connection is chosen.
  document.addEventListener("change", (event) => {
    const input = event.target;
    const form = input instanceof Element ? input.closest("[data-model-form]") : null;
    if (!form || !input.matches("[data-picker-value]") || input.closest(modelPicker)) return;
    const field = form.querySelector("[data-model-field]");
    if (field) field.hidden = !connectionId.test(input.value);
    const picker = form.querySelector(modelPicker);
    if (!picker) return;
    const model = JSON.parse(form.closest("[data-defaults]")?.dataset.defaults ?? "{}")[input.value] ?? "";
    picker.querySelector("[data-picker-value]").value = model;
    picker.querySelector("[data-picker-text]").textContent = model || "Choose a model";
    delete picker.dataset.loaded;
    fill(picker, []);
  });

  // The connection page lists the models that the connection offers. The page never waits for the provider.
  const modelList = document.querySelector("[data-model-list]");
  if (modelList) {
    const status = modelList.querySelector("[data-model-status]");
    const count = modelList.querySelector("[data-model-count]");
    const items = modelList.querySelector("ul");
    fetchModels(modelList.dataset.modelList).then((result) => {
      const models = result.models ?? [];
      for (const model of models) {
        const row = document.createElement("li");
        row.className = "settings-row";
        row.textContent = model;
        items.append(row);
      }
      if (models.length > 0) {
        count.textContent = String(models.length);
        status.hidden = true;
        items.hidden = false;
      } else {
        status.textContent = result.error ?? "No models found.";
      }
    });
  }
})();
