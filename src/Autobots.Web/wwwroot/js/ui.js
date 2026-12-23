// Small behaviors of the shared UI: picker, confirm dialog, mobile drawer, account menu and theme.
// Every handler is delegated from the document, so content that htmx swaps in works without a rescan.

const options = (picker) => Array.from(picker.querySelectorAll("[role=option]"));
const visible = (picker) => options(picker).filter((option) => !option.hidden);

// Pop a popover under (or above) the control that opened it. The popover sits in the top layer, so it needs fixed coordinates.
const place = (popover, anchor) => {
  const rect = anchor.getBoundingClientRect();
  // A picker list is at least as wide as its control, so the two line up.
  if (popover.matches(".picker-popover")) popover.style.minWidth = `${Math.min(rect.width, window.innerWidth - 16)}px`;
  const width = popover.offsetWidth;
  const left = Math.max(8, Math.min(rect.left, window.innerWidth - width - 8));
  const below = window.innerHeight - rect.bottom;
  popover.style.left = `${left}px`;
  if (below < 280 && rect.top > below) {
    popover.style.top = "auto";
    popover.style.bottom = `${window.innerHeight - rect.top + 4}px`;
  } else {
    popover.style.bottom = "auto";
    popover.style.top = `${rect.bottom + 4}px`;
  }
};

const filter = (picker, query) => {
  const text = query.trim().toLowerCase();
  let shown = 0;
  const custom = picker.querySelector("[data-picker-custom]");
  const listed = options(picker).filter((option) => option !== custom);
  for (const option of listed) {
    option.hidden = text !== "" && !(option.dataset.search ?? "").includes(text);
    if (!option.hidden) shown++;
  }
  // A picker that allows its own value offers the search text when no option has it exactly.
  if (custom) {
    const value = query.trim();
    custom.hidden = value === "" || listed.some((option) => option.dataset.value === value);
    custom.dataset.value = value;
    custom.dataset.label = value;
    custom.querySelector("span").textContent = value;
    if (!custom.hidden) shown++;
  }
  // A group heading stays only while one of its options shows.
  for (const group of picker.querySelectorAll("[data-picker-group]")) {
    let next = group.nextElementSibling;
    let any = false;
    while (next && !next.hasAttribute("data-picker-group")) {
      if (!next.hidden) any = true;
      next = next.nextElementSibling;
    }
    group.hidden = !any;
  }
  const empty = picker.querySelector("[data-picker-empty]");
  if (empty) empty.hidden = shown > 0;
};

const choose = (picker, option) => {
  const input = picker.querySelector("[data-picker-value]");
  const label = picker.querySelector("[data-picker-text]");
  for (const other of options(picker)) other.setAttribute("aria-selected", String(other === option));
  if (input) {
    input.value = option.dataset.value ?? "";
    input.dispatchEvent(new Event("change", { bubbles: true }));
  }
  if (label) label.textContent = option.dataset.label ?? option.textContent.trim();
  picker.querySelector("[popover]")?.hidePopover();
  picker.querySelector("[data-picker-button]")?.focus();
  // A picker whose value belongs to a form with data-picker-submit saves at once, like the template of a new bot.
  if (input?.form?.matches("[data-picker-submit]")) input.form.requestSubmit();
};

document.addEventListener("toggle", (event) => {
  const popover = event.target;
  if (!(popover instanceof HTMLElement) || !popover.matches(".picker-popover, .account-menu")) return;
  if (event.newState !== "open") return;
  const anchor = document.querySelector(`[popovertarget="${popover.id}"]`);
  if (anchor) place(popover, anchor);
  const search = popover.querySelector("[data-picker-search]");
  if (search instanceof HTMLInputElement) {
    search.value = "";
    filter(popover.closest("[data-picker]"), "");
    search.focus();
  }
}, true);

// An open list has fixed coordinates, so it follows its control when the page scrolls or the window changes size.
// It closes when the control leaves the screen.
const follow = (event) => {
  for (const popover of document.querySelectorAll(".picker-popover:popover-open")) {
    if (event.target instanceof Node && popover.contains(event.target)) continue;
    const anchor = document.querySelector(`[popovertarget="${popover.id}"]`);
    if (!anchor) continue;
    const rect = anchor.getBoundingClientRect();
    if (rect.bottom < 0 || rect.top > window.innerHeight) popover.hidePopover();
    else place(popover, anchor);
  }
};
document.addEventListener("scroll", follow, { capture: true, passive: true });
window.addEventListener("resize", follow);

// The sidebar keeps the bots and groups that show their chats in a cookie. The server reads it, so the next page opens the same entries.
document.addEventListener("toggle", (event) => {
  const tree = event.target;
  const group = tree instanceof HTMLDetailsElement ? tree.closest("[data-bot-tree], [data-group-tree]") : null;
  if (!group) return;
  const open = [...group.querySelectorAll("details[open]")].map((details) => details.closest("[data-open-id]")?.dataset.openId).filter(Boolean);
  document.cookie = `${group.dataset.botTree ?? group.dataset.groupTree}=${open.join(".")}; path=/; max-age=31536000; samesite=lax`;
}, true);

document.addEventListener("input", (event) => {
  const search = event.target;
  if (search instanceof HTMLInputElement && search.matches("[data-picker-search]")) {
    filter(search.closest("[data-picker]"), search.value);
  }
});

document.addEventListener("click", (event) => {
  const target = event.target instanceof Element ? event.target : null;
  if (!target) return;
  const option = target.closest("[role=option]");
  if (option instanceof HTMLElement && option.closest("[data-picker]")) {
    choose(option.closest("[data-picker]"), option);
    return;
  }
  if (target.closest("[data-drawer-toggle]")) {
    document.body.classList.toggle("drawer-open");
  } else if (target.closest(".drawer-backdrop, .app-sidebar a")) {
    document.body.classList.remove("drawer-open");
  }
});

document.addEventListener("keydown", (event) => {
  if (event.key === "Escape") document.body.classList.remove("drawer-open");
  const picker = event.target instanceof Element ? event.target.closest("[data-picker]") : null;
  if (!picker) return;
  const list = visible(picker);
  const index = list.indexOf(document.activeElement);
  if (event.key === "ArrowDown" || event.key === "ArrowUp") {
    event.preventDefault();
    const next = event.key === "ArrowDown" ? Math.min(index + 1, list.length - 1) : Math.max(index - 1, 0);
    list[next]?.focus();
  } else if (event.key === "Enter" && index >= 0) {
    event.preventDefault();
    choose(picker, list[index]);
  } else if (event.key === "Enter" && event.target.matches("[data-picker-search]")) {
    event.preventDefault();
    if (list[0]) choose(picker, list[0]);
  }
});

// The authentication picker of the add server form shows the fields of the chosen mode.
document.addEventListener("change", (event) => {
  const input = event.target;
  const form = input instanceof Element ? input.closest("[data-auth-form]") : null;
  if (!form || !input.matches("[data-picker-value]")) return;
  for (const section of form.querySelectorAll("[data-auth]")) section.hidden = section.dataset.auth !== input.value;
});

// A form with data-confirm asks first in a dialog. The form submits on "Confirm".
document.addEventListener("submit", (event) => {
  const form = event.target;
  if (!(form instanceof HTMLFormElement) || !form.dataset.confirm || form.dataset.confirmed) return;
  const dialog = document.getElementById("confirm-dialog");
  if (!(dialog instanceof HTMLDialogElement)) return;
  event.preventDefault();
  dialog.querySelector("[data-confirm-title]").textContent = form.dataset.confirmTitle ?? "Are you sure?";
  dialog.querySelector("[data-confirm-body]").textContent = form.dataset.confirm;
  dialog.querySelector("[data-confirm-ok]").textContent = form.dataset.confirmLabel ?? "Confirm";
  dialog.returnValue = "";
  dialog.addEventListener("close", () => {
    if (dialog.returnValue !== "ok") return;
    form.dataset.confirmed = "true";
    form.requestSubmit();
    delete form.dataset.confirmed;
  }, { once: true });
  dialog.showModal();
}, true);

// Theme: "system" removes the attribute so the operating system decides.
const theme = document.querySelector("[data-theme-select]");
if (theme instanceof HTMLSelectElement) {
  theme.value = localStorage.getItem("theme") ?? "system";
  theme.addEventListener("change", () => {
    if (theme.value === "system") {
      localStorage.removeItem("theme");
      document.documentElement.removeAttribute("data-theme");
    } else {
      localStorage.setItem("theme", theme.value);
      document.documentElement.dataset.theme = theme.value;
    }
  });
}

// Command palette: Ctrl+K or Cmd+K opens a list of the links of the sidebar. Type to filter, Enter to go.
const palette = document.getElementById("palette");
if (palette instanceof HTMLDialogElement) {
  const search = palette.querySelector("[data-palette-search]");
  const list = palette.querySelector("[data-palette-list]");
  const render = () => {
    const needle = search.value.trim().toLowerCase();
    list.replaceChildren();
    const seen = new Set();
    for (const link of document.querySelectorAll(".app-sidebar a[href], .account-menu a[href]")) {
      const label = link.textContent.trim();
      if (!label || seen.has(link.pathname) || !label.toLowerCase().includes(needle)) continue;
      seen.add(link.pathname);
      const item = document.createElement("li");
      const anchor = document.createElement("a");
      anchor.href = link.href;
      anchor.textContent = label;
      item.append(anchor);
      list.append(item);
    }
    list.firstElementChild?.firstElementChild.classList.add("active");
  };
  document.addEventListener("keydown", (event) => {
    if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "k") {
      event.preventDefault();
      search.value = "";
      render();
      palette.showModal();
      search.focus();
    }
  });
  search.addEventListener("input", render);
  search.addEventListener("keydown", (event) => {
    if (event.key === "Enter") {
      event.preventDefault();
      list.querySelector("a")?.click();
    }
  });
}

// The custom color swatch of the bot form. The color input selects the radio and gives it the chosen color.
for (const type of ["click", "input"]) {
  document.addEventListener(type, (event) => {
    const input = event.target;
    if (!(input instanceof HTMLInputElement) || input.type !== "color") return;
    const swatch = input.closest(".swatch-custom");
    const radio = swatch?.querySelector("input[type=radio]");
    if (!radio) return;
    radio.value = input.value;
    radio.checked = true;
    const mark = swatch.querySelector(".avatar");
    mark.style.setProperty("--bot", input.value);
  });
}
