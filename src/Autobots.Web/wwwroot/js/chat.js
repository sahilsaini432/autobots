// Live chat. The server sends a signal with no content. The page then reads the data again.
(() => {
  const live = document.querySelector("[data-live-topic]");
  if (!live || !window.signalR) return;
  const topic = live.dataset.liveTopic;
  const url = live.dataset.liveUrl;
  const isThread = live.id === "messages";

  // The message list scrolls by itself on the chat page. On other layouts the window scrolls.
  const scroller = () => (live.scrollHeight > live.clientHeight ? live : document.documentElement);
  const nearBottom = () => {
    const el = scroller();
    return el.scrollTop + el.clientHeight >= el.scrollHeight - 96;
  };
  const toBottom = () => {
    const el = scroller();
    el.scrollTop = el.scrollHeight;
  };

  const localTimes = () =>
    live.querySelectorAll("time[datetime]").forEach((el) => {
      el.textContent = new Date(el.dateTime).toLocaleString([], { dateStyle: "medium", timeStyle: "short" });
    });

  const showTitle = (encoded) => {
    const heading = document.querySelector(".chat-heading");
    if (!encoded || !heading) return;
    const title = decodeURIComponent(encoded);
    heading.dataset.chatTitle = title;
    heading.querySelector("h1").textContent = title;
    document.querySelectorAll(`.chat-link[data-chat-id="${heading.dataset.chatId}"]`).forEach((link) => {
      link.dataset.chatTitle = title;
      link.querySelector("span").textContent = title;
    });
  };

  let loading = false;
  let again = false;
  async function refresh() {
    if (loading) {
      again = true;
      return;
    }
    loading = true;
    try {
      do {
        again = false;
        const response = await fetch(url, { headers: { Accept: "text/html" }, credentials: "same-origin" });
        if (!response.ok) break;
        if (isThread) showTitle(response.headers.get("X-Chat-Title"));
        const html = await response.text();
        // A page answers with a full document. A fragment answers with the list only.
        const inner = new DOMParser().parseFromString(html, "text/html").querySelector("[data-live-topic]");
        const stick = isThread && nearBottom();
        live.innerHTML = inner ? inner.innerHTML : html;
        localTimes();
        // Other scripts (for example the page charts) draw their parts of the new content.
        live.dispatchEvent(new CustomEvent("live:updated", { bubbles: true }));
        if (stick) toBottom();
      } while (again);
    } finally {
      loading = false;
    }
  }

  const connection = new signalR.HubConnectionBuilder()
    .withUrl("/hubs/chat", { skipNegotiation: true, transport: signalR.HttpTransportType.WebSockets })
    // Wait longer after each failed try, and never give up.
    .withAutomaticReconnect({ nextRetryDelayInMilliseconds: (c) => Math.min(30000, 1000 * 2 ** c.previousRetryCount) })
    .build();
  connection.on("changed", (changed) => {
    if (changed === topic) refresh();
  });
  connection.on("resync", refresh);
  // A new socket may have missed signals, so subscribe again and read once.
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

  document.addEventListener("visibilitychange", () => {
    if (document.visibilityState === "visible") refresh();
  });
  window.addEventListener("online", refresh);

  localTimes();
  if (isThread) toBottom();

  const form = document.getElementById("composer");
  if (!form) return;

  const post = async (action) => {
    const token = form.querySelector("input[name=__RequestVerificationToken]");
    await fetch(action, {
      method: "POST",
      body: new URLSearchParams(token ? { __RequestVerificationToken: token.value } : {}),
      credentials: "same-origin",
    }).catch(() => {});
    refresh();
  };
  // The list is replaced after each signal, so one handler on the list serves every approval button.
  live.addEventListener("click", (event) => {
    const button = event.target.closest("[data-decide]");
    if (!button) return;
    button.disabled = true;
    post(button.dataset.decide);
  });
  // Esc stops the active reply. An open menu, dialog or drawer takes Esc first.
  document.addEventListener("keydown", (event) => {
    if (event.key !== "Escape" || event.defaultPrevented || event.isComposing) return;
    if (document.querySelector(":popover-open, dialog[open]") || document.body.classList.contains("drawer-open")) return;
    const run = live.querySelector("[data-stop-run]");
    if (!run || run.dataset.stopping) return;
    run.dataset.stopping = "1";
    post(run.dataset.stopRun);
  });
  // A copy button on a message puts its text on the clipboard.
  live.addEventListener("click", async (event) => {
    const button = event.target.closest("[data-copy]");
    if (!button) return;
    const message = button.closest(".message");
    const copy = Array.from(message.querySelectorAll(".markdown"), (m) => m.innerText.trim()).join("\n\n");
    try {
      await navigator.clipboard.writeText(copy);
      button.setAttribute("aria-label", "Copied");
    } catch {
      button.setAttribute("aria-label", "Copy failed");
    }
  });
  const text = form.querySelector("textarea");
  const files = form.querySelector("input[type=file]");
  const error = document.getElementById("composer-error");
  const fileNote = document.getElementById("composer-files");
  let nonce = crypto.randomUUID();
  let sending = false;

  // The draft stays in this browser, per chat, until the message is sent. The box grows with the text.
  const draftKey = `draft:${form.getAttribute("action")}`;
  const grow = () => {
    text.style.height = "auto";
    text.style.height = `${Math.min(text.scrollHeight, 192)}px`;
  };
  try {
    text.value = localStorage.getItem(draftKey) ?? "";
  } catch {
    // Storage can be off. The draft is then not kept.
  }
  grow();
  text.addEventListener("input", () => {
    grow();
    try {
      if (text.value) localStorage.setItem(draftKey, text.value);
      else localStorage.removeItem(draftKey);
    } catch {
      // Storage can be off.
    }
  });

  // A group chat tags a bot with "@". The names come from a JSON script element on the page. The list sits outside the message list, so a refresh leaves the draft and the list alone.
  const tagScript = document.getElementById("group-bots");
  let tagNames = [];
  if (tagScript) {
    try {
      tagNames = JSON.parse(tagScript.textContent || "[]");
    } catch {
      tagNames = [];
    }
  }
  const composerBox = form.querySelector(".composer-box");
  const tagList = document.createElement("div");
  tagList.id = "tag-list";
  tagList.className = "tag-list";
  tagList.setAttribute("role", "listbox");
  tagList.hidden = true;
  if (composerBox && tagNames.length) composerBox.before(tagList);
  let tagOpen = false;
  let tagActive = 0;
  let tagStart = 0;
  let tagMatches = [];
  const closeTagList = () => {
    tagOpen = false;
    tagMatches = [];
    tagList.hidden = true;
    tagList.replaceChildren();
    text.removeAttribute("aria-activedescendant");
    text.setAttribute("aria-expanded", "false");
  };
  const setTagActive = (index) => {
    if (!tagMatches.length) return;
    tagActive = ((index % tagMatches.length) + tagMatches.length) % tagMatches.length;
    tagList.querySelectorAll('[role="option"]').forEach((option, i) => {
      option.classList.toggle("active", i === tagActive);
      option.setAttribute("aria-selected", String(i === tagActive));
    });
    tagList.querySelector(`#tag-option-${tagActive}`)?.scrollIntoView({ block: "nearest" });
    text.setAttribute("aria-activedescendant", `tag-option-${tagActive}`);
  };
  const renderTagList = () => {
    tagList.replaceChildren();
    tagMatches.forEach((name, i) => {
      const option = document.createElement("div");
      option.className = i === tagActive ? "tag-option active" : "tag-option";
      option.id = `tag-option-${i}`;
      option.setAttribute("role", "option");
      option.setAttribute("aria-selected", String(i === tagActive));
      option.textContent = name;
      option.addEventListener("click", () => pickTag(name));
      tagList.append(option);
    });
    tagList.hidden = tagMatches.length === 0;
    tagOpen = tagMatches.length > 0;
    text.setAttribute("aria-expanded", String(tagOpen));
    if (tagOpen) text.setAttribute("aria-activedescendant", `tag-option-${tagActive}`);
    else text.removeAttribute("aria-activedescendant");
  };
  const pickTag = (name) => {
    const end = text.selectionStart ?? text.value.length;
    const inserted = `@${name} `;
    text.value = text.value.slice(0, tagStart) + inserted + text.value.slice(end);
    const cursor = tagStart + inserted.length;
    text.setSelectionRange(cursor, cursor);
    closeTagList();
    text.dispatchEvent(new Event("input", { bubbles: true }));
    text.focus();
  };
  const updateTagList = () => {
    if (!tagNames.length) return;
    const cursor = text.selectionStart ?? text.value.length;
    const before = text.value.slice(0, cursor);
    const match = before.match(/(?:^|\s)@([^\n@]*)$/);
    if (!match) {
      if (tagOpen) closeTagList();
      return;
    }
    tagStart = cursor - match[1].length - 1;
    const query = match[1].toLowerCase();
    tagMatches = tagNames.filter((name) => name.toLowerCase().includes(query));
    tagActive = 0;
    renderTagList();
  };
  if (tagNames.length) {
    tagList.addEventListener("mousedown", (event) => event.preventDefault());
    text.addEventListener("input", updateTagList);
    text.addEventListener("blur", () => setTimeout(closeTagList, 0));
  }

  files.addEventListener("change", () => {
    fileNote.textContent = Array.from(files.files, (f) => f.name).join(", ");
  });
  text.addEventListener("keydown", (event) => {
    if (tagOpen && tagMatches.length) {
      if (event.key === "ArrowDown") {
        event.preventDefault();
        setTagActive(tagActive + 1);
        return;
      }
      if (event.key === "ArrowUp") {
        event.preventDefault();
        setTagActive(tagActive - 1);
        return;
      }
      if (event.key === "Enter" || event.key === "Tab") {
        event.preventDefault();
        pickTag(tagMatches[tagActive]);
        return;
      }
      if (event.key === "Escape") {
        event.preventDefault();
        event.stopPropagation();
        closeTagList();
        return;
      }
    }
    if (event.key === "Enter" && !event.shiftKey && !event.isComposing) {
      event.preventDefault();
      form.requestSubmit();
    }
  });
  form.addEventListener("submit", async (event) => {
    event.preventDefault();
    if (sending || (!text.value.trim() && files.files.length === 0)) return;
    sending = true;
    error.hidden = true;
    const data = new FormData(form);
    data.set("nonce", nonce);
    try {
      const response = await fetch(form.action, { method: "POST", body: data, credentials: "same-origin" });
      if (response.ok) {
        text.value = "";
        grow();
        try {
          localStorage.removeItem(draftKey);
        } catch {
          // Storage can be off.
        }
        files.value = "";
        fileNote.textContent = "";
        nonce = crypto.randomUUID();
        // The new message is at the end, so follow it there.
        toBottom();
        refresh();
      } else {
        const body = await response.json().catch(() => ({}));
        error.textContent = body.error || "The message was not sent. Try again.";
        error.hidden = false;
      }
    } catch {
      error.textContent = "The message was not sent. Check the connection and try again.";
      error.hidden = false;
    } finally {
      sending = false;
    }
  });
})();
