(() => {
  const panel = document.querySelector("[data-oauth-topic]");
  if (!panel) return;

  const status = panel.querySelector("#oauth-status");
  const checkButton = panel.querySelector("[data-check-sign-in]");
  const topic = panel.dataset.oauthTopic;
  const statusUrl = panel.dataset.oauthStatusUrl;

  panel.querySelector("[data-copy-code]")?.addEventListener("click", async (event) => {
    const button = event.currentTarget;
    try {
      await navigator.clipboard.writeText(button.dataset.copyCode);
      button.textContent = "Copied";
    } catch {
      button.textContent = "Select the code to copy";
    }
  });

  let reading = false;
  async function refresh() {
    if (reading || !status) return;
    reading = true;
    if (checkButton) checkButton.disabled = true;
    try {
      const response = await fetch(statusUrl, {
        headers: { Accept: "application/json" },
        credentials: "same-origin",
      });
      if (!response.ok) {
        const body = await response.json().catch(() => ({}));
        status.textContent = body.error || "Could not check sign-in. Try again.";
        return;
      }

      const result = await response.json();
      if (result.status === "connected") {
        // Go to the page of the new connection, when the server named it.
        const id = result.connection?.id;
        window.location.replace(id ? `/settings/models/connections/${id}` : "/settings/models");
      } else if (result.status === "failed") {
        status.textContent = "Sign-in failed or expired. Start over to try again.";
      } else {
        status.textContent = "Waiting for you to sign in.";
      }
    } catch {
      status.textContent = "Could not check sign-in. Check your connection and try again.";
    } finally {
      reading = false;
      if (checkButton) checkButton.disabled = false;
    }
  }

  checkButton?.addEventListener("click", refresh);
  document.addEventListener("visibilitychange", () => {
    if (document.visibilityState === "visible") refresh();
  });
  window.addEventListener("online", refresh);
  window.addEventListener("focus", refresh);

  if (!window.signalR) {
    if (status) status.textContent = "Sign in, then use Check sign-in to continue.";
    return;
  }

  const connection = new signalR.HubConnectionBuilder()
    .withUrl("/hubs/chat", { skipNegotiation: true, transport: signalR.HttpTransportType.WebSockets })
    .withAutomaticReconnect({ nextRetryDelayInMilliseconds: (c) => Math.min(30000, 1000 * 2 ** c.previousRetryCount) })
    .build();
  connection.on("changed", (changed) => {
    if (changed === topic) refresh();
  });
  connection.on("resync", refresh);
  connection.onreconnected(async () => {
    await connection.invoke("Subscribe", topic);
    refresh();
  });

  async function start(delay) {
    try {
      await connection.start();
      await connection.invoke("Subscribe", topic);
      refresh();
    } catch {
      setTimeout(() => start(Math.min(30000, delay * 2)), delay);
    }
  }
  connection.onclose(() => start(1000));
  start(1000);
})();
