(() => {
  const provider = document.getElementById("model-provider");
  const baseUrl = document.getElementById("model-base-url");
  const apiKey = document.getElementById("model-api-key");
  if (!(provider instanceof HTMLSelectElement) || !(baseUrl instanceof HTMLInputElement) || !(apiKey instanceof HTMLInputElement)) return;

  function updateBaseUrl() {
    const option = provider.selectedOptions[0];
    if (!option) return;

    const previousDefault = baseUrl.dataset.providerDefault || "";
    const nextDefault = option.dataset.defaultBaseUrl || "";
    if (!baseUrl.value || baseUrl.value === previousDefault) baseUrl.value = nextDefault;
    baseUrl.required = option.dataset.baseUrlRequired === "true";
    baseUrl.dataset.providerDefault = nextDefault;
    updateApiKeyRequirement();
  }

  function updateApiKeyRequirement() {
    const preset = Array.from(document.querySelectorAll("#address-presets option")).find(
      (option) => option.dataset.provider === provider.value && option.value === baseUrl.value,
    );
    apiKey.required = preset?.dataset.apiKeyRequired === "true";
  }

  provider.addEventListener("change", updateBaseUrl);
  baseUrl.addEventListener("input", updateApiKeyRequirement);
  baseUrl.addEventListener("change", updateApiKeyRequirement);
  updateBaseUrl();
})();
