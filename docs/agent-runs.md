# Agent runs: streamed replies

`src/Autobots.Agent` holds the run logic. Both `api` and `worker` host it.
No tools exist yet. A run is one bot reply.

## Flow

1. A user message goes to a thread that has a bot.
2. In the transaction of the message, `RunDispatch.AttachAsync` runs after the thread row is locked.
   - In a one-to-one chat, if a run is active, it takes the message as steering. Nothing else is written.
   - In a one-to-one chat, if no run is active, it adds a `runs` row (`queued`) and a `run_jobs` row (the backup job).
3. After the commit, `ChatService` calls `IRunWaker.Wake(runId)`.
   `RunHost` starts the run at once as its own task in the same process. No queue, slot or poll sits in front of it.
4. `RunExecutor.ExecuteAsync` takes the lease `run:{id}` and gets a fence, then loops over turns.

A group chat can hold an active run for more than one bot. `GroupDispatch` checks each tagged bot alone. See [groups](groups.md).

## Lease and fence

- The lease uses `LeaseStore`. The fence grows with each new holder (`leases_fence_seq`).
- Every write of the run goes through `GuardAsync`. It opens a transaction, calls `AssertHeldAsync(key, fence)`
  (this locks the lease row), then writes. A holder with an old fence gets `LeaseLostException` and writes nothing.
- A heartbeat renews the lease every `HeartbeatInterval` (10 s, lease `LeaseTtl` 30 s).
  It also pushes the backup job to now plus attempt timeout plus margin, and reads the run status.
  If the renew fails, the attempt ends with `LeaseLost`. If the status is `cancelled`, the attempt stops.

## Turn loop and steering

- A turn is one streaming call on `IChatClient`. The context is the bot instructions and all messages of the thread.
  A file is named in the text only, because no tools exist yet.
- When the stream ends, the executor locks the run row (`SELECT ... FOR UPDATE`) and looks for user messages
  with a sequence above the last one the turn read.
  - If one exists, the next turn starts. This is the steering.
  - If none exists, the run is set to `completed` and its backup job is deleted.
- The sender of a message takes the same row lock, so a message cannot arrive between the check and the end of the run.
  The lock order is thread row, then run row for the sender, and lease row, then run row for the executor. No cycle exists.

## Decision: how tokens reach the browser

The rule in `AGENTS.md` is that clients do not poll and that signals carry no content.
So no hub event carries a token delta.

- The executor writes the growing reply into one `messages` row (role `bot`) with `"partial": true` in its text block.
  It writes at most once for each `FlushInterval` (250 ms).
- In the same transaction it calls `pg_notify` on `thread:{id}`. The signal reaches the browser as before.
- The browser reads the message list again after the signal. The page shows the longer text.
- The final write removes the `partial` mark.

Why this way:

- One path serves the live view, a page that loads late, a reconnect and a process that takes over the run.
- The partial message is the checkpoint. A taker needs no other state.
- The cost is a read of the list for each flush. The 250 ms limit bounds it.

## Backup job

`run_jobs` has one row for each active run: `run_id`, `run_at`, `attempts`.

| Event | Job |
| --- | --- |
| Run made due | Row added in the same transaction. `run_at` = now + attempt timeout (10 min) + margin (30 s). |
| Heartbeat | `run_at` moves forward. |
| Clean failure | `run_at` = now, `attempts` + 1, run back to `queued`. After 3 attempts the run is `failed`, job deleted. |
| Handover | `run_at` = now. |
| Success, stop, permanent failure | Row deleted. |

A model role with no model is a permanent failure. The run ends at once with a message in `runs.error`.
The chat page shows it.
A run takes its model in this order: the model pinned in the run, the model of the bot (main role only), the space override, then the account default.

## Handover and recovery

- On graceful stop, `RunHost.StopAsync` cancels the handover token. Each executor saves the partial reply,
  sets the run to `queued` and the job to now, releases the lease, then sends `pg_notify('autobots_runs', runId)`.
- `RunWakeListener` (worker) hears the notification and wakes the run at once.
- `RunSweeper` (worker, every 5 s) is the slow safety net. It wakes a run when
  - its backup job is due (a lost start or a failed attempt), or
  - the run is `running` and its lease has expired (a dead holder).
- A woken run takes the lease first. A run that is alive is never started twice.
- A taker continues the partial reply when it is the last message of the thread.
  It sends the reply so far as an assistant message, then `ReplyPrompts.ContinueReply`, and appends to the same row.
  If a newer message follows the partial reply, the taker closes the partial reply and starts a new message.

## Stop

`POST /api/spaces/{id}/threads/{threadId}/run/stop` sets the run to `cancelled` and deletes the job.
The holder sees it at its next write or heartbeat, saves the text so far and ends.
`GET .../run` returns `{ status, error }` for the newest run. The chat page shows Replying and Stop from it.

## Group chats

A group chat has a group and no single bot. `LoadContextAsync` reads the context of both kinds of chat. For a group chat, it calls `LoadGroupMessagesAsync`, which clears `nudged` and reads the messages under the thread lock. It keeps the tool calls and results of the bot, and shows other messages as `[Name]` and the text. `TryCompleteGroupAsync` locks the thread row, then the run row. It checks `nudged`, ends the run, and `GroupDispatch.FromCompletionAsync` starts the next bots from tags or `asked_by`. `RunDispatch.StateAsync` returns the newest run of each bot for a group chat.

## Not verified here

- A real model provider. Tests use a fake `IChatClient`.
- A real `api` stop and `worker` takeover under Aspire. Tests call the executor, the host and the sweeper directly.
