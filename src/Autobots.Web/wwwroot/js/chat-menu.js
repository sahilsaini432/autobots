// The menu of a chat: right-click a chat, or use the button in the chat header. It renames, exports and deletes.
// Right-click a bot in the navigation bar to chat with it, open its settings, start or stop its computer or delete it.
const menu = document.getElementById("chat-menu");
const renameDialog = document.getElementById("rename-dialog");
if (menu && renameDialog) {
  let current = null;
  const back = () => location.pathname + location.search;

  const open = (element, x, y) => {
    current = { id: element.dataset.chatId, title: element.dataset.chatTitle ?? "", label: element.textContent.trim() };
    // A bot in the roster has no chat of its own, so only "Chat with bot" shows for it.
    const hasChat = Boolean(current.id);
    const botId = element.dataset.botId ?? "";
    const groupId = element.dataset.groupId ?? "";
    const newChat = menu.querySelector("[data-chat-new]");
    newChat.hidden = !botId && !groupId;
    newChat.querySelector("[name=botId]").value = botId;
    newChat.querySelector("[name=groupId]").value = groupId;
    newChat.querySelector("span").textContent = groupId ? "Chat with group" : "Chat with bot";
    for (const item of menu.querySelectorAll("[data-chat-rename], [data-chat-export], [data-chat-delete]")) item.hidden = !hasChat;
    // An element with a bot and no chat is the bot itself. It gets "Bot settings" and "Delete bot".
    const isBot = !hasChat && Boolean(botId) && !groupId;
    const settings = menu.querySelector("[data-bot-settings]");
    const removeBot = menu.querySelector("[data-bot-delete]");
    settings.hidden = !isBot;
    removeBot.hidden = !isBot;
    if (isBot) {
      settings.href = `/bots/${botId}`;
      removeBot.action = `/bots/${botId}/delete`;
    }
    // A bot without a computer has no state, so it gets no power item.
    const state = isBot ? element.dataset.computer : "";
    const power = menu.querySelector("[data-bot-power]");
    power.hidden = !state;
    if (state) {
      const running = state === "running";
      power.action = `/bots/${botId}/computer/${running ? "stop" : "start"}`;
      power.querySelector("[name=returnUrl]").value = back();
      power.querySelector("span").textContent = running ? "Stop computer" : "Start computer";
    }
    if (hasChat) {
      menu.querySelector("[data-chat-export]").href = `/chats/${current.id}/export`;
      const remove = menu.querySelector("[data-chat-delete]");
      remove.action = `/chats/${current.id}/delete`;
      remove.querySelector("[name=returnUrl]").value = back();
    }
    menu.showPopover();
    const room = 8;
    const left = Math.min(x, window.innerWidth - menu.offsetWidth - room);
    const top = Math.min(y, window.innerHeight - menu.offsetHeight - room);
    menu.style.left = `${Math.max(room, left)}px`;
    menu.style.top = `${Math.max(room, top)}px`;
    [...menu.querySelectorAll("[role=menuitem]")].find((item) => item.offsetParent)?.focus();
  };

  document.addEventListener("contextmenu", (event) => {
    // Only a chat, or a bot's own row in the navigation bar, has this menu. All other places keep the browser menu.
    const target = event.target instanceof Element ? event.target.closest("[data-chat-id], .bot-tree > summary, .group-tree > summary") : null;
    if (!target || event.target.closest("input, textarea")) return;
    event.preventDefault();
    open(target.closest("[data-chat-id], .bot-entry, .group-entry"), event.clientX, event.clientY);
  });

  document.addEventListener("click", (event) => {
    const button = event.target instanceof Element ? event.target.closest("[data-chat-menu]") : null;
    if (!button) return;
    const box = button.getBoundingClientRect();
    open(button.closest("[data-chat-id]"), box.left, box.bottom + 4);
  });

  menu.addEventListener("click", (event) => {
    const target = event.target instanceof Element ? event.target : null;
    if (target?.closest("[data-chat-rename]")) {
      menu.hidePopover();
      const form = renameDialog.querySelector("form");
      form.action = `/chats/${current.id}/rename`;
      form.querySelector("[name=returnUrl]").value = back();
      const input = form.querySelector("[name=title]");
      input.value = current.title || current.label;
      renameDialog.showModal();
      input.select();
    } else if (target?.closest("[data-chat-export]")) {
      menu.hidePopover();
    }
  });

  renameDialog.querySelector("[data-rename-cancel]").addEventListener("click", () => renameDialog.close());
}
