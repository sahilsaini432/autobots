# Chats and realtime signals

## Rule

The server sends a signal with no content after a write commits.
The client then reads the data again over the normal API.
A client never polls.
Reconnect, focus and `online` events also make the client read again.

## Parts

1. The API writes a message and commits.
2. The API runs `SELECT pg_notify('autobots_signals', topic)`.
3. Each api instance holds one `LISTEN` connection (`SignalListener`).
4. The listener sends `changed(topic)` to the SignalR group with the same name.
5. The browser gets the signal and fetches `/chats/{id}/messages` again.

Postgres `LISTEN/NOTIFY` gives every api instance each signal.
No sticky session and no Redis backplane are needed.
If the listener loses its connection, it connects again and sends `resync` to all clients.

## Topics

| Topic | Meaning |
| --- | --- |
| `thread:{threadId}` | The messages of one thread changed. |
| `threads:{spaceId}:{accountId}` | The thread list of one account in one space changed. |

The hub method `Subscribe(topic)` checks the topic before it joins the group.
A thread topic needs a thread of the signed-in account.
A list topic needs the same account and a space membership.
A thread belongs to the account that made it, so other space members cannot read it.

## Decision: how SignalR reaches the browser

The browser cannot call the API directly.
The Web app forwards `/hubs/**` to the API with YARP.
The route uses the service discovery address `https+http://api`.

Why not a relay in Web:

- A relay in Web would need its own `LISTEN` connection and its own authorization checks.
  That repeats the API rules in a second place.
- The API keeps the one source of truth for who may join a topic.

How the proxy works:

- The cookie of the browser goes through the proxy, so the hub sees the same session as the API routes.
- The client uses only the WebSockets transport and skips negotiation.
  A WebSocket stays on one api instance, so two replicas need no sticky session.
- Antiforgery checks apply to MVC actions only, so the proxy route is not affected.

## Attachments

`POST /api/spaces/{id}/attachments` stores the file under `DATA_DIR/attachments/{space}/{file}`.
The file is not readable until a message of the account holds it.
`POST .../messages` links the files and puts a block in the message.
The Web app streams the download and sets `Content-Disposition: attachment` and `nosniff`.

## Not done yet

- Tools for the bot. See `docs/dotnet/agent-runs.md` for bot replies.
- Edit and delete of single messages.
