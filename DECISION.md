## Issue #19 - Supervisor in .NET and the computer image
_Branch: cs-port-v2 · 2026-12-15_

**Decisions**
- **Placement:** the supervisor is a host-side daemon, as in the TypeScript stack (`infra/sandboxes/supervisor`). It owns the Docker socket; api and worker talk to it over HTTP with a bearer token · `src/Autobots.Supervisor/`
- **Endpoints:** computers (create, inspect, stop, delete), exec, and screens (ensure, list, release, screenshot, click, type, scroll). File endpoints are not ported: the file tools use exec commands (`SandboxFiles`), so every provider gets files · `src/Autobots.Supervisor/Program.cs`
- **Provider:** `DockerSandboxProvider` becomes `SupervisorSandboxProvider`, an HTTP client of the supervisor. It no longer talks to Docker directly. `Sandbox:SupervisorUrl` and `Sandbox:SupervisorToken` configure it · `src/Autobots.Agent/Computers/SupervisorSandboxProvider.cs`
- **Exec:** docker exec with the TypeScript timeout wrapper (`sandboxTimeoutCommand`) when a request gives `timeoutMs`, exit codes, and a near-limit reading after a failed command · `src/Autobots.Supervisor/ExecService.cs`
- **Telemetry:** the supervisor uses the shared service defaults (OTLP logs, traces, metrics) and adds process metrics. Each exec makes a span, so the api trace continues into the supervisor. The traceparent of the api call flows through the HTTP client automatically · `src/Autobots.Supervisor/Program.cs`
- **AOT:** the project publishes as a native AOT binary · `src/Autobots.Supervisor/Autobots.Supervisor.csproj`
- **Computer image:** the AppHost builds `infra/sandboxes/computer` and gives the image it built to the supervisor as `Sandbox:Image`. Aspire tags a Dockerfile image with a generated tag, so the AppHost reads the exact reference back from the resource model (`TryGetContainerImageName`) instead of guessing it. The image needs no Node and no supervisor code: the supervisor runs commands through Docker exec · `src/Autobots.AppHost/AppHost.cs`
- **Screens:** the supervisor manages one X display, one window manager and one Chromium profile per bot screen, with lazy start, a 30-minute idle close, screenshots and input actions, as `docs/computer-runtime.md` describes. The noVNC stream for view and control is issue #20 · `src/Autobots.Supervisor/ScreenService.cs`, `src/Autobots.Supervisor/ScreenScripts.cs`

**During implementation**
- **Egress:** the setting `SANDBOX_COMPUTER_EGRESS` (open, restricted, auto) is ported with a simplified probe: the supervisor runs the computer image and tests external reachability. The host firewall rule machinery of the TypeScript stack is not ported; `open` stays the default · `src/Autobots.Supervisor/EgressProbe.cs`
- **Docker socket:** the provider code already reaches Docker with the default `Docker.DotNet` settings; the supervisor keeps that · `src/Autobots.Supervisor/ComputerStore.cs`
- **Workspace folder:** the workspace volume is mounted at `/home/autobots`, the home of the computer image. A folder the image does not have, such as `/workspace`, is made root-owned when Docker creates the mount point, so the computer could not write to it. The home of the image is already owned by the computer user, so the volume takes its write access. The tool descriptions name the home folder instead of `/workspace` · `src/Autobots.Supervisor/SupervisorOptions.cs`, `src/Autobots.Supervisor/ComputerStore.cs`, `src/Autobots.Agent/Tools/Computer.ToolDefinition.cs`
- **Computer identity:** the image turns on the `nss_wrapper` identity lookup through its own environment, but it makes the lookup files in its startup script, which the supervisor does not run. Without the files every command prints lookup errors to its standard error. The container start sources the startup script of the image first, so every later command keeps a clean identity · `src/Autobots.Supervisor/ComputerStore.cs`
- **Computer image change:** the issue asks to update the computer Dockerfile and remove Node. Nothing changes there. The image already has no Node, and the TypeScript supervisor is a host-side service with its own image, so the .NET supervisor replaces that service and not anything inside the computer image. The image already has every tool the supervisor runs: Docker exec, Xvfb, fluxbox, the browser, xdotool and imagemagick · `infra/sandboxes/computer/Dockerfile`

**Out of scope**
- Screen view and control from the PWA, model screen tools, and the computer-use model role: issue #20.
- The screen gateway, terminal, page browser and GPU support of the TypeScript supervisor.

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
