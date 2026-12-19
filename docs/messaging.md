# Messaging apps: Discord

`src/Autobots.Messaging` connects a bot to a messaging app. Discord is the first app.
The feature is off until a member saves a bot token for a bot. Without a token, no process connects to Discord.

## Parts

| Part | Role |
| --- | --- |
| `IMessagingProvider`, `IMessagingSession` | The interface of an app. The core code knows only this interface. |
| `MessagingCatalog` | Product data: the id, label and credential name of each app. The web page shows what the server sends. |
| `DiscordProvider` | Discord.Net gateway client. It maps Discord channels to conversations. |
| `MessagingService` | Checks a token with the app, stores it encrypted, and sends `pg_notify('autobots_messaging')`. |
| `MessagingRelay` | Inbound: adds a user message to the thread and wakes the run at once. Outbound: sends finished bot messages. |
| `MessagingHost`, `MessagingListener` (worker) | Hold the open connections. The listener wakes the host at once. |

## Flow

1. A member saves a token on `/bots/{id}/messaging`. The API asks Discord who the bot is, then stores the token encrypted.
2. The host (worker) hears the notification. It takes the lease `messaging:{connection id}`, then opens the gateway.
   One process holds one connection. The interval of the host (10 s) is only a safety net.
3. A Discord message for the bot reaches `MessagingRelay.ReceiveAsync`. It finds or makes the thread of the conversation,
   adds the user message (nonce `discord:{message id}`, so a repeat is ignored) and calls `RunDispatch.AttachAsync`.
   After the commit it wakes the run in the same process.
4. A thread signal wakes the host. `DeliverAsync` sends each finished bot message after `messaging_conversations.delivered_seq`.
   A message with `"partial": true` waits, so the app gets whole replies only.

## Discord rules

- A DM is one conversation.
- A mention in a server channel opens a public thread on that message. The thread is the conversation, and the bot replies there.
- In a thread, the bot answers a message that mentions it or replies to it.
  If `Messaging:Discord:MessageContentIntent` is `true`, it answers every message in a thread that it made.
  That intent is privileged: the owner must also enable it in the developer portal.
- Replies are split into pieces of 2000 characters. Replies never ping anyone.

## Decisions

- **Own project:** `Autobots.Messaging`, not a new `Autobots.Core` - the issue names `Autobots.Core`, but that project does not exist and one catalog does not justify it.
- **Library:** Discord.Net.WebSocket 3.x - it is stable. NetCord is still a beta release.
- **Host in the worker only:** the API only stores the token and notifies. The gateway is a long-lived connection, so it fits the worker.
- **Lease per connection:** reuses `LeaseStore`. A second worker takes over when the first one stops.
- **Delivery is at least once:** a crash between the send and the save of `delivered_seq` sends the reply again.
- **Owner of the thread:** the account that connected the bot. All Discord users who talk to the bot share that account in Autobots.
- **Group messages:** the text starts with the sender name, so the model can tell people apart.
- **Files:** the text names the file and its URL. The files stay in Discord, because attachment storage is local to the API.
- **Credential:** `ConnectRequest` is the only place a token enters. The API never returns it. Only space admins can change a connection.

## Out of scope

- Files that the bot sends (no tools exist yet).
- A message to the person when a run fails.
- Other messaging apps.
