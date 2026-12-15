## Issue #18 - Sandbox logs and metrics in Aspire
_Branch: issue-18 · 2026-12-15_

**Decisions**
- **Watcher:** the production version of the spike watcher. It shows every container with the label `autobots.sandbox=true` under `sandboxes`, with state, properties and console log · `src/Autobots.AppHost/SandboxResourceWatcher.cs`
- **Resource name:** the provider names each computer `sandbox-<bot-slug>-<id>` (or `sandbox-team-<id>`), so the dashboard shows the bot · `src/Autobots.Agent/Computers/ComputerService.cs`
- **Telemetry wiring:** the AppHost gives api and worker `SANDBOX_OTLP_ENDPOINT`, `SANDBOX_OTLP_PROTOCOL` and `SANDBOX_OTLP_HEADERS`. The provider puts `OTEL_EXPORTER_OTLP_*` and `OTEL_SERVICE_NAME` in each container · `src/Autobots.AppHost/SandboxTelemetry.cs`, `src/Autobots.Agent/Computers/DockerSandboxProvider.cs`
- **Metrics:** a plain container reports nothing. The AppHost reads the Docker stats of each running container and exports `container.cpu.utilization` and `container.memory.usage` with the container name as the service name · `src/Autobots.AppHost/SandboxMetrics.cs`
- **Trace link:** the shell tool passes the `TRACEPARENT` of its span to the command, so a program in the container can join the trace · `src/Autobots.Agent/Tools/ComputerTools.cs`
- **Console log:** the shell tool writes one line per command to the stdout of the container (`/proc/1/fd/1`), which the dashboard streams. A write failure never changes the command result · `src/Autobots.Agent/Tools/ComputerTools.cs`

**Tradeoffs accepted**
- The container-side exec span (the container joining the trace) arrives with the .NET supervisor (#19). Until then the trace shows the api run span and the tool span, and the container receives `TRACEPARENT`.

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
