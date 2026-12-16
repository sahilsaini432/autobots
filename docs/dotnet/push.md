# Push notifications and offline use

## Push

The app sends standard Web Push messages with VAPID. No vendor account is necessary: each browser has its own push
service, and the server posts to the endpoint that the browser gave.

- The first process that needs the VAPID key pair makes it and keeps it in `vapid_keys`. The private key is kept under
  Data Protection. A second process that makes a pair at the same time keeps the first row.
- Set `Push:Subject` to a `mailto:` or `https:` contact. Some push services refuse the default.
- A browser subscribes in **Settings > Notifications > Turn on for this device**. The row goes in
  `push_subscriptions`. When another account signs in on the same browser, the row moves to that account.
- Sign-out deletes the subscription of the browser and its offline chats.

### When a push goes out

| Event | Setting | Text |
| --- | --- | --- |
| A run completes | Replies | The bot name and the start of the reply |
| A run of a routine completes | Routine results | The bot name and the start of the result |
| A run waits for an approval | Approval requests | The bot name and the tool |

The run executor sends the push after the commit that changes the run. A push is best effort, with a 10-second
timeout. A push service that answers 404 or 410 makes the server delete the subscription. A tap opens the chat. The
service worker does not show a push for a chat that is open and in focus.

The settings are for each space. No row means a push for all three events.

### API

- `GET /api/push/key`
- `POST /api/push/subscriptions` with `{ "endpoint": "https://...", "keys": { "p256dh": "...", "auth": "..." } }`
- `POST /api/push/subscriptions/remove` with `{ "endpoint": "..." }`
- `GET` and `PUT /api/spaces/{id}/notifications` with `{ "replies": true, "approvals": true, "routines": true }`

An endpoint must be an `https` address, and the push client reaches only public addresses, as `web_fetch` does.

## Offline

The service worker keeps the app shell, the chat list and the last 20 chat pages that the person opened. A page comes
from the network first; when the network is down, the worker shows the copy it keeps, or the offline page.

## Not ported

Native mobile push, email notifications, quiet hours.
