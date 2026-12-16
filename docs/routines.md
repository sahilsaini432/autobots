# Routines: tasks on a schedule

A routine makes a bot do one task on a cron schedule. The cron expression has five fields.
It uses the time zone of the account that made the routine (`accounts.time_zone`, UTC if unknown).

## Flow

1. `RoutineScheduler` (worker) sleeps until the earliest `routines.next_run_at`. It never sleeps longer than `RunOptions.SweepInterval`.
2. For each due routine it opens a transaction and takes the routine row with `FOR UPDATE SKIP LOCKED`.
   Two workers never fire the same routine.
3. It locks the chat row and looks for an active run in the chat.
   - If a run is active, the routine waits. It stays due, and a later pass tries it again.
   - If no run is active, it adds the prompt as a user message and calls `RunDispatch.AttachAsync`.
     The run gets `trigger = routine` and `routine_id`.
4. It sets `last_run_at` and the next `next_run_at` (the next match after now), then commits.
5. After the commit it calls `IRunWaker.Wake`. The run starts at once in this process. The backup job covers a crash.

A routine fires at most once for each pass. Times that pass while it waits or is paused do not run later.

## Chat

The first run makes the chat (a thread of the account and the bot). If the account deletes the chat,
the next run makes a new one. An archived bot pauses its routines.

## API

`/api/spaces/{id}/routines`: `GET`, `POST`, `POST {routineId}/pause`, `POST {routineId}/resume`, `DELETE {routineId}`.
An account sees only its own routines. The PWA page is `/routines`.

## Not verified here

- A change of the account time zone does not move `next_run_at` until the routine fires or resumes. No setting changes the zone yet.
- The wait of a routine in a busy chat ends at the next pass (at most `SweepInterval`), not at the exact end of the run.
