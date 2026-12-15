## Issue #22 - Routines
_Branch: issue-22 - 2026-12-15_

**Decisions**
- **Schedule:** Cronos, five-field cron, evaluated in the time zone of the owning account - the issue asks for it · `src/Autobots.Agent/Routines/RoutineSchedule.cs`
- **Owner and chat:** add `account_id` and nullable `thread_id` to `routines` (additive migration, the table is unused) · `src/Autobots.Data/Migrations/*RoutineOwner.cs`
- **Scheduler:** worker hosted service, sleeps to the next due time, `FOR UPDATE SKIP LOCKED` per routine - no double fire across workers · `src/Autobots.Agent/Routines/RoutineScheduler.cs`
- **Wait for the chat:** if the chat has an active run the routine stays due and a later pass retries - a routine message must not steer a run · `src/Autobots.Agent/Routines/RoutineScheduler.cs`
- **Run start:** reuse `RunDispatch.AttachAsync`, then set `trigger` and `routine_id`; wake after commit - no change to shared run code · `src/Autobots.Agent/Routines/RoutineScheduler.cs`
- **API:** routines are private to the owner account, like chats · `src/Autobots.Api/Routines/`
- **PWA:** `/routines` page with list, create, pause or resume, delete · `src/Autobots.Web/Controllers/RoutinesController.cs`

**During implementation**
- **Chat made lazily:** the first run creates the chat, and a deleted chat is made again (FK `SET NULL`) - one code path · `RoutineScheduler.cs`

**Tradeoffs accepted**
- A busy chat is retried at the next pass (at most the sweep interval), not at the exact end of the run.
- Changing the account time zone does not move `next_run_at` until the next fire or resume.

**Out of scope**
- Edit of a routine, non-cron triggers, per-routine model.
