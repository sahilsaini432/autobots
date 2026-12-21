// Service worker: keeps the app shell and the recent chats offline, and shows push notifications.
// Change CACHE when a shell file changes.
const CACHE = "autobots-shell-v3";
// The pages that a person can read offline: the chat list and the most recent chats. Sign-out deletes this cache.
const PAGES = "autobots-pages-v1";
const MAX_CHATS = 20;
const SHELL = [
  "/offline",
  "/css/site.css",
  "/js/htmx.min.js",
  "/js/app.js",
  "/manifest.webmanifest",
  "/icons/icon-192.png",
  "/icons/icon-512.png",
];

self.addEventListener("install", (event) => {
  event.waitUntil(caches.open(CACHE).then((cache) => cache.addAll(SHELL)).then(() => self.skipWaiting()));
});

self.addEventListener("activate", (event) => {
  event.waitUntil(
    caches
      .keys()
      .then((keys) => Promise.all(keys.filter((key) => key !== CACHE && key !== PAGES).map((key) => caches.delete(key))))
      .then(() => self.clients.claim()),
  );
});

self.addEventListener("fetch", (event) => {
  const request = event.request;
  const url = new URL(request.url);
  if (request.method !== "GET" || url.origin !== self.location.origin || url.pathname.startsWith("/api/")) {
    return;
  }

  // A page comes from the network. A chat page also goes into the page cache, so it shows offline later.
  if (request.mode === "navigate") {
    const keep = isReadable(url);
    event.respondWith(
      fetch(request)
        .then((response) => {
          if (keep && response.ok && !response.redirected) {
            const copy = response.clone();
            event.waitUntil(keepPage(url, copy));
          }
          return response;
        })
        .catch(async () => (keep && (await caches.match(url.pathname, { cacheName: PAGES }))) || caches.match("/offline")),
    );
    return;
  }

  // A shell file comes from the cache first, and the cache updates in the background.
  if (SHELL.includes(url.pathname) || url.pathname.startsWith("/icons/")) {
    event.respondWith(
      caches.match(request).then((cached) => {
        const fresh = fetch(request).then((response) => {
          if (response.ok) {
            const copy = response.clone();
            caches.open(CACHE).then((cache) => cache.put(request, copy));
          }
          return response;
        });
        return cached ?? fresh;
      }),
    );
  }
});

function isReadable(url) {
  return url.search === "" && (url.pathname === "/" || url.pathname === "/chats" || /^\/chats\/[0-9a-f-]{36}$/.test(url.pathname));
}

async function keepPage(url, response) {
  const cache = await caches.open(PAGES);
  await cache.put(url.pathname, response);
  // The cache keeps the order of insertion, so the oldest chats come first.
  const chats = (await cache.keys()).filter((key) => /^\/chats\/./.test(new URL(key.url).pathname));
  const old = chats.slice(0, Math.max(0, chats.length - MAX_CHATS));
  await Promise.all(old.map((key) => cache.delete(key)));
}

self.addEventListener("push", (event) => {
  let data = {};
  try {
    data = event.data?.json() ?? {};
  } catch {
    data = {};
  }
  const url = typeof data.url === "string" && data.url.startsWith("/") && !data.url.startsWith("//") ? data.url : "/";
  event.waitUntil(
    (async () => {
      // The person reads this chat now, so a notification adds nothing.
      const windows = await self.clients.matchAll({ type: "window", includeUncontrolled: true });
      if (windows.some((client) => client.focused && new URL(client.url).pathname === url)) return;
      await self.registration.showNotification(String(data.title || "Autobots"), {
        body: String(data.body || ""),
        tag: data.tag ? String(data.tag) : undefined,
        icon: "/icons/icon-192.png",
        badge: "/icons/icon-192.png",
        data: { url },
      });
    })(),
  );
});

self.addEventListener("notificationclick", (event) => {
  event.notification.close();
  const url = event.notification.data?.url || "/";
  event.waitUntil(
    (async () => {
      const windows = await self.clients.matchAll({ type: "window", includeUncontrolled: true });
      const open = windows.find((client) => new URL(client.url).pathname === url) ?? windows[0];
      if (open) {
        await open.focus();
        if (new URL(open.url).pathname !== url && "navigate" in open) await open.navigate(url);
        return;
      }
      await self.clients.openWindow(url);
    })(),
  );
});
