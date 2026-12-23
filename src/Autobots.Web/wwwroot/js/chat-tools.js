// The work area of the chat page: the terminal and the screen panes, their dividers and the control lease.
(() => {
  const area = document.querySelector(".chat-workspace");
  if (!area) return;

  // The rail lists the files and pages of the messages. It reads the links that the server rendered, so it has no state of its own. A group chat has no tools, so this part runs before the tool check.
  const railBox = area.querySelector("[data-rail-files]");
  const railList = area.querySelector("[data-rail-list]");
  const messages = document.getElementById("messages");
  const renderRail = () => {
    if (!railBox || !railList || !messages) return;
    const seen = new Set();
    const items = [];
    for (const link of messages.querySelectorAll("a.attachment, a.page-card")) {
      if (seen.has(link.href)) continue;
      seen.add(link.href);
      const chip = document.createElement("a");
      chip.className = "chip";
      chip.href = link.href;
      if (link.hasAttribute("download")) chip.setAttribute("download", "");
      const label = link.querySelector(".attachment-name, strong")?.textContent.trim();
      chip.textContent = label || "File";
      chip.title = chip.textContent;
      const item = document.createElement("li");
      item.append(chip);
      items.push(item);
    }
    railList.replaceChildren(...items);
    railBox.hidden = items.length === 0;
  };
  renderRail();
  messages?.addEventListener("live:updated", renderRail);

  if (!area.querySelector(".chat-tools")) return;

  const tools = area.querySelector(".chat-tools");
  const host = area.querySelector(".terminal-pane .shell");
  const screenPane = area.querySelector(".screen-pane");
  const power = area.querySelector("[data-computer-power]");
  const composer = document.querySelector("#composer textarea");
  const token = document.querySelector("input[name=__RequestVerificationToken]")?.value ?? "";
  const renewUrl = `/bots/${area.dataset.botId}/screen/renew`;
  const giveBackUrl = `/bots/${area.dataset.botId}/screen/give-back`;

  let shell = null;
  let held = false;
  let heartbeat = null;

  const startHeartbeat = () => {
    if (heartbeat) return;
    heartbeat = setInterval(() => {
      fetch(renewUrl, { method: "POST", headers: { RequestVerificationToken: token } }).catch(() => {});
    }, 60000);
  };

  const release = () => {
    if (!held || area.dataset.terminal === "on" || area.dataset.screen === "on") return;
    clearInterval(heartbeat);
    heartbeat = null;
    held = false;
    fetch(giveBackUrl, { method: "POST", headers: { RequestVerificationToken: token }, keepalive: true }).catch(() => {});
  };

  const setTool = (name, on) => {
    area.dataset[name] = on ? "on" : "off";
    area.querySelectorAll(`[data-tool-toggle="${name}"]`).forEach((toggle) => toggle.setAttribute("aria-pressed", String(on)));
    if (name === "terminal") {
      if (on) {
        if (!shell) {
          shell = window.openShell(host, {
            onStart: () => {
              held = true;
              startHeartbeat();
              // A shell starts a stopped computer, so the power control must show it.
              if (power) htmx.trigger(power, "chat:computer");
              // The panel shows the control holder, so it must follow a new takeover.
              if (area.dataset.screen === "on") htmx.trigger(screenPane, "chat:screen");
              release();
            },
          });
          requestAnimationFrame(() => shell?.focus());
        }
      } else if (shell) {
        shell.close();
        shell = null;
        composer?.focus();
        release();
      }
      return;
    }
    if (on) {
      htmx.trigger(screenPane, "chat:screen");
    } else {
      // Emptying the pane stops the remote view stream of the closed panel.
      screenPane.replaceChildren();
      release();
    }
  };

  area.querySelectorAll("[data-tool-toggle]").forEach((button) => {
    button.addEventListener("click", () => {
      const name = button.dataset.toolToggle;
      setTool(name, area.dataset[name] !== "on");
    });
  });

  // The sidebar shows the bot as offline when its computer is stopped, so it follows each new state of the power card.
  power?.addEventListener("htmx:afterSwap", () => {
    const running = power.querySelector(".computer-state")?.dataset.running;
    const presence = document.querySelector(`.bot-entry[data-bot-id="${area.dataset.botId}"] .bot-presence`);
    if (!running || !presence) return;
    const label = running === "true" ? "Online" : "Offline";
    presence.dataset.online = running;
    const status = presence.querySelector(".bot-status");
    status.title = label;
    status.querySelector(".visually-hidden").textContent = label;
  });

  // The terminal and the screen need a computer that runs, so a stop closes them.
  area.addEventListener("computer:stopped", () => {
    setTool("terminal", false);
    setTool("screen", false);
  });

  // Capture phase: the shortcut must act before xterm reads the key.
  window.addEventListener(
    "keydown",
    (event) => {
      if (!event.ctrlKey || event.altKey || event.metaKey || event.code !== "Backquote") return;
      if (matchMedia("(max-width: 58rem)").matches) return;
      event.preventDefault();
      event.stopPropagation();
      const name = event.shiftKey ? "screen" : "terminal";
      setTool(name, area.dataset[name] !== "on");
    },
    true,
  );

  // The beacon still arrives after the page is gone, so the lease ends with the page.
  window.addEventListener("pagehide", () => {
    if (!held) return;
    const form = new FormData();
    form.set("__RequestVerificationToken", token);
    navigator.sendBeacon(giveBackUrl, form);
  });

  const apply = (axis, value) => {
    area.style.setProperty(`--split-${axis}`, `${value}%`);
    area.querySelector(`.split[data-split="${axis}"]`).setAttribute("aria-valuenow", String(Math.round(value)));
  };

  const save = (axis, value) => {
    try {
      localStorage.setItem(`chat.split.${axis}`, String(value));
    } catch {
      // Storage can be blocked. The size is then not kept.
    }
  };

  area.querySelectorAll(".split").forEach((split) => {
    const axis = split.dataset.split;
    let value = 50;

    const clamp = (n) => Math.min(80, Math.max(20, n));
    const set = (next) => {
      value = next;
      apply(axis, value);
    };
    const valueAt = (event) => {
      const rect = axis === "x" ? area.getBoundingClientRect() : tools.getBoundingClientRect();
      const offset = axis === "x" ? event.clientX - rect.left : event.clientY - rect.top;
      const span = axis === "x" ? rect.width : rect.height;
      return Math.round(clamp((offset / span) * 100) * 10) / 10;
    };

    split.addEventListener("pointerdown", (event) => {
      if (event.button !== 0) return;
      event.preventDefault();
      split.setPointerCapture(event.pointerId);
      area.classList.add("dragging");
    });

    split.addEventListener("pointermove", (event) => {
      if (!split.hasPointerCapture(event.pointerId)) return;
      set(valueAt(event));
    });

    const endDrag = (event) => {
      split.releasePointerCapture(event.pointerId);
      area.classList.remove("dragging");
      save(axis, value);
    };
    split.addEventListener("pointerup", endDrag);
    split.addEventListener("pointercancel", endDrag);

    split.addEventListener("keydown", (event) => {
      const back = axis === "x" ? "ArrowLeft" : "ArrowUp";
      const forward = axis === "x" ? "ArrowRight" : "ArrowDown";
      let delta = 0;
      if (event.key === back) delta = -5;
      else if (event.key === forward) delta = 5;
      else return;
      event.preventDefault();
      set(clamp(value + delta));
      save(axis, value);
    });

    split.addEventListener("dblclick", () => {
      set(50);
      save(axis, 50);
    });

    try {
      const stored = Number(localStorage.getItem(`chat.split.${axis}`));
      if (stored >= 20 && stored <= 80) set(stored);
    } catch {
      // Storage can be blocked.
    }
  });
})();
