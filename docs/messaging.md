# Messaging apps: Discord and Microsoft Teams

`src/Autobots.Messaging` connects a bot to a messaging app. Discord and Microsoft Teams are the apps.
The feature is off until a member saves credentials for a bot. Without credentials, no process connects to an app.
Each bot has its own Discord bot or its own Teams bot. There are no webhooks.

## Parts

| Part | Role |
| --- | --- |
| `IMessagingProvider`, `IMessagingSession` | The interface of an app. The core code knows only this interface. |
| `MessagingCatalog` | Product data: the id, label, help text and credential fields of each app. The web page shows what the server sends. |
| `DiscordProvider` | Discord.Net gateway client. It maps Discord channels to conversations. |
| `TeamsProvider` | `Microsoft.Teams.Apps` socket-mode client. It maps Teams conversations to conversations. |
| `MessagingService` | Checks the credential fields of an app, stores the credential encrypted, and sends `pg_notify('autobots_messaging')`. |
| `MessagingRelay` | Inbound: adds a user message to the thread and wakes the run at once. Outbound: sends finished bot messages. |
| `MessagingHost`, `MessagingListener` (worker) | Hold the open connections. The listener wakes the host at once. |

## Flow

1. A member saves the credential fields of an app on `/bots/{id}/messaging`. The API checks each field, asks the app to check the credential, and stores the credential encrypted.
   Discord has one field: the bot token. Teams has three fields: the client ID, the client secret and the tenant ID.
   A second save for the same app replaces the credential.
2. The host (worker) hears the notification. It takes the lease `messaging:{connection id}`, then opens the connection.
   One process holds one connection. The interval of the host (10 s) is only a safety net.
   If the open fails, the host waits and tries again. The wait doubles after each failure, from 10 s to at most 5 min.
   After a replaced credential, the host tries at once, and the wait starts again from 10 s.
   If the session is lost, or the stored credential differs from the open one, the host closes the connection and opens it again.
3. A message for the bot reaches `MessagingRelay.ReceiveAsync`. It finds or makes the thread of the conversation,
   adds the user message (nonce `{provider}:{message id}`, so a repeat is ignored) and calls `RunDispatch.AttachAsync`.
   After the commit it wakes the run in the same process.
   When an app gives a reply address, the relay saves the newest one in `messaging_conversations.reply_address`.
   Teams gives a service URL. Discord gives none; the conversation id is enough.
4. A thread signal wakes the host. `DeliverAsync` sends each finished bot message after `messaging_conversations.delivered_seq`.
   It passes the stored reply address to the session. Discord ignores it.
   A message with `"partial": true` waits, so the app gets whole replies only.

## Set up Discord

1. Create an application in the Discord developer portal.
2. Add a bot to the application.
3. Copy the bot token.
4. Invite the bot to the server.
5. Paste the token on `/bots/{id}/messaging`.

## Set up Teams

1. Install the Teams CLI, version 3.1.0 or later. Sign in.
2. Run `teams app create --name "Planner" --messaging-mode socket`.
3. Paste `CLIENT_ID`, `CLIENT_SECRET` and `TENANT_ID` into the three fields on `/bots/{id}/messaging`.
4. Get the link with `teams app get <appId> --install-link` and open it to install the bot in Teams.

Each Autobots bot needs its own Teams app.

## Discord rules

- A DM is one conversation.
- A mention in a server channel opens a public thread on that message. The thread is the conversation, and the bot replies there.
- In a thread, the bot answers a message that mentions it or replies to it.
  If `Messaging:Discord:MessageContentIntent` is `true`, it answers every message in a thread that it made.
  That intent is privileged: the owner must also enable it in the developer portal.
- Replies are split into pieces of 2000 characters. Replies never ping anyone.

## Teams rules

- A personal chat is one conversation.
- In a group chat or a channel, the bot answers when a person mentions it.
- Each channel thread is one conversation.
- Replies are split into pieces of 20,000 characters.

## Notices

- `DeliverAsync` sends a notice for the newest run of a conversation when that run waits for an approval or has failed.
- When the run waits for an approval, the bot sends: "I need your approval to use `tool`. Open Autobots to decide." The bot names each pending tool once, in backticks, and joins the names with ", ".
- When the run has failed, the bot sends: "I could not finish the reply. Open Autobots to see the error."
- Each wait or failure gives one notice. `messaging_conversations.noticed_at` holds the `UpdatedAt` time of the last run that caused a notice.

## Limits of Teams

- Socket mode is a public preview. Microsoft recommends it only for development and test.
- Only a new bot can use it.
- Teams does not send again the messages that arrive while Autobots is offline.
- The Teams tenant must permit the upload of custom apps.
- The bot does not read files from Teams.

## Decisions

- **Own project:** `Autobots.Messaging`, not a new `Autobots.Core` - the issue names `Autobots.Core`, but that project does not exist and one catalog does not justify it.
- **Library:** Discord.Net.WebSocket 3.x - it is stable. NetCord is still a beta release.
- **Teams library:** `Microsoft.Teams.Apps` - socket mode gives an outbound connection, so the server needs no public address.
- **One small host for each Teams connection:** the package refuses socket mode next to a web server.
- **Direct token request before the socket:** the package needs about 22 seconds to report a wrong secret.
- **Host in the worker only:** the API only stores the credential and notifies. The connection is a long-lived connection, so it fits the worker.
- **Lease per connection:** reuses `LeaseStore`. A second worker takes over when the first one stops.
- **Delivery is at least once:** a crash between the send and the save of `delivered_seq` sends the reply again.
- **Owner of the thread:** the account that connected the bot. All Discord and Teams users who talk to the bot share that account in Autobots.
- **Group messages:** the text starts with the sender name, so the model can tell people apart.
- **Files:** the text names the file and its URL. The files stay in Discord, because attachment storage is local to the API.
- **Credential:** `ConnectRequest` is the only place a credential enters. The API never returns it. Only space admins can change a connection.
- **Notice text:** The notice contains no error text and no tool arguments, because they can contain private data.
- **Approval stays in Autobots:** All people who talk to the bot share the rights of one account, so the bot gives no approval action in Discord or Teams.

## Out of scope

- Files that the bot sends (no tools exist yet).
- Approval from Discord or Teams.
