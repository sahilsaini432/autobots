// Turns Web Push on or off for this browser. The page posts to the web app, which passes each call to the API.
// On iPhone and iPad, a browser can get a push only after the person adds the app to the Home Screen.
(() => {
  const $ = (id) => document.getElementById(id);
  const box = $("push-device");
  if (!box) return;

  const supported = "serviceWorker" in navigator && "PushManager" in window && "Notification" in window;
  const token = () => document.querySelector("input[name=__RequestVerificationToken]")?.value ?? "";
  const post = (path, fields) =>
    fetch(path, { method: "POST", body: new URLSearchParams({ __RequestVerificationToken: token(), ...fields }), credentials: "same-origin" });

  const keyBytes = (base64Url) => {
    const text = atob(base64Url.replace(/-/g, "+").replace(/_/g, "/").padEnd(Math.ceil(base64Url.length / 4) * 4, "="));
    return Uint8Array.from(text, (c) => c.charCodeAt(0));
  };

  const save = (subscription) => {
    const json = subscription.toJSON();
    return post("/push/subscribe", { endpoint: json.endpoint, p256dh: json.keys.p256dh, auth: json.keys.auth });
  };

  function showError(message) {
    $("push-error").textContent = message;
    $("push-error").hidden = !message;
  }

  async function render() {
    box.hidden = false;
    if (!supported) {
      $("push-state").textContent = "This browser cannot show notifications. On iPhone, add the app to the Home Screen first.";
      return;
    }
    const registration = await navigator.serviceWorker.ready;
    const subscription = await registration.pushManager.getSubscription();
    const blocked = Notification.permission === "denied";
    $("push-state").textContent = subscription
      ? "On for this device."
      : blocked
        ? "Notifications are blocked for this site in the browser settings."
        : "Off for this device.";
    $("push-on").hidden = !!subscription || blocked;
    $("push-off").hidden = !subscription;
    // Keeps the server in step, for example after another account signed in on this browser.
    if (subscription) await save(subscription);
  }

  $("push-on").addEventListener("click", async () => {
    showError("");
    try {
      if ((await Notification.requestPermission()) !== "granted") return render();
      const response = await fetch("/push/key", { credentials: "same-origin" });
      if (!response.ok) throw new Error("The server did not give a push key.");
      const { publicKey } = await response.json();
      const registration = await navigator.serviceWorker.ready;
      const subscription = await registration.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: keyBytes(publicKey) });
      if (!(await save(subscription)).ok) throw new Error("The server did not save this device.");
    } catch (error) {
      showError(error.message || "Notifications could not be turned on.");
    }
    await render();
  });

  $("push-off").addEventListener("click", async () => {
    showError("");
    const registration = await navigator.serviceWorker.ready;
    const subscription = await registration.pushManager.getSubscription();
    if (subscription) {
      await post("/push/unsubscribe", { endpoint: subscription.endpoint });
      await subscription.unsubscribe();
    }
    await render();
  });

  render().catch(() => showError("Notifications could not be read."));
})();
