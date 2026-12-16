if ("serviceWorker" in navigator) {
  window.addEventListener("load", () => navigator.serviceWorker.register("/sw.js"));
}

document.querySelectorAll("[data-integration-catalog]").forEach((catalog) => {
  const search = catalog.querySelector("[data-catalog-search]");
  const status = catalog.querySelector("[data-catalog-status]");
  const tiles = Array.from(catalog.querySelectorAll("[data-search]"));
  if (!(search instanceof HTMLInputElement) || !(status instanceof HTMLElement)) return;

  const update = () => {
    const query = search.value.trim().toLowerCase();
    let shown = 0;
    for (const tile of tiles) {
      tile.hidden = !(tile.dataset.search ?? "").toLowerCase().includes(query);
      if (!tile.hidden) shown++;
    }
    status.textContent = shown > 0 ? `${shown} integrations` : "No integrations match.";
  };

  search.addEventListener("input", update);
  update();
});

// The browser sends this event only when the app can be installed. Until then the button stays hidden.
let installEvent = null;
const installButton = () => document.getElementById("install-button");

window.addEventListener("beforeinstallprompt", (event) => {
  event.preventDefault();
  installEvent = event;
  const button = installButton();
  if (button) button.hidden = false;
});

window.addEventListener("appinstalled", () => {
  installEvent = null;
  const button = installButton();
  if (button) button.hidden = true;
});

document.addEventListener("click", async (event) => {
  if (!installEvent || !event.target.closest("#install-button")) return;
  const prompt = installEvent;
  installEvent = null;
  installButton().hidden = true;
  await prompt.prompt();
});

// Sign-out removes what this browser keeps for the account: the offline chats and the push subscription.
document.addEventListener("submit", async (event) => {
  const form = event.target;
  if (!(form instanceof HTMLFormElement) || form.getAttribute("action") !== "/sign-out" || form.dataset.cleared) return;
  event.preventDefault();
  form.dataset.cleared = "true";
  try {
    const registration = await navigator.serviceWorker?.getRegistration();
    const subscription = await registration?.pushManager?.getSubscription();
    if (subscription) {
      const body = new URLSearchParams(new FormData(form));
      body.set("endpoint", subscription.endpoint);
      await fetch("/push/unsubscribe", { method: "POST", body, credentials: "same-origin" });
      await subscription.unsubscribe();
    }
    await window.caches?.delete("autobots-pages-v1");
  } finally {
    form.submit();
  }
});
