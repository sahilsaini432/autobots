# Issue 19 — Supervisor in .NET and the computer image · Manual Test Plan

The .NET supervisor (`src/Autobots.Supervisor`) replaces the TypeScript host-side supervisor
(`infra/sandboxes/supervisor`). It owns the Docker socket and makes the computer containers. The
computer image (`infra/sandboxes/computer`) is unchanged: it already has no Node and every tool the
supervisor runs.

> **Prerequisites**
> - Docker Desktop running.
> - .NET 10 SDK.
> - Branch `cs-port-v2` checked out at the repo root.
> - `curl` available. The commands below use a POSIX shell (Git Bash or WSL).

---

## Setup

Build the computer image the supervisor runs, then start the supervisor on `127.0.0.1:7091` with a
test token. Keep it running in one terminal.

```bash
docker build -t autobots-computer-test infra/sandboxes/computer
```

```bash
SANDBOX_SUPERVISOR_TOKEN=test-token Sandbox__Image=autobots-computer-test \
  dotnet run --project src/Autobots.Supervisor
```

Wait for `Now listening on: http://127.0.0.1:7091`. Run the test commands in a second terminal.

---

## Test 1 — The computer image builds with no Node

| Step | Action | Expected |
|------|--------|----------|
| 1 | `docker run --rm --entrypoint sh autobots-computer-test -c 'command -v node || echo no-node'` | `no-node` |

**Verify:** the image the .NET supervisor runs carries no Node runtime.

---

## Test 2 — The supervisor refuses a request without the token

| Step | Action | Expected |
|------|--------|----------|
| 1 | `curl -s -o /dev/null -w '%{http_code}' -X POST http://127.0.0.1:7091/computers -H 'Content-Type: application/json' -d '{}'` | `401` |

**Verify:** a request with no bearer token never reaches the supervisor.

---

## Test 3 — Create a computer and run a command

| Step | Action | Expected |
|------|--------|----------|
| 1 | Create the computer (see body below). | `{"name":"sandbox-manual","state":"running"}` |
| 2 | Run `id` (see body below). | `exitCode` `0`, `stdout` holds `uid=1000(autobots)`, `stderr` empty |
| 3 | Write and read a file (see body below). | `stdout` holds `hello` |

Create:

```bash
curl -s -X POST http://127.0.0.1:7091/computers \
  -H 'Authorization: Bearer test-token' -H 'Content-Type: application/json' \
  -d '{"computerId":"11111111-1111-1111-1111-111111111111","spaceId":"22222222-2222-2222-2222-222222222222","botId":null,"name":"sandbox-manual","scope":"private"}'
```

Run `id` — the standard error must stay empty (no `NWRAP_ERROR` identity noise):

```bash
curl -s -X POST http://127.0.0.1:7091/computers/sandbox-manual/exec \
  -H 'Authorization: Bearer test-token' -H 'Content-Type: application/json' \
  -d '{"command":["id"]}'
```

Write and read in the home folder:

```bash
curl -s -X POST http://127.0.0.1:7091/computers/sandbox-manual/exec \
  -H 'Authorization: Bearer test-token' -H 'Content-Type: application/json' \
  -d '{"command":["sh","-c","echo hello > probe.txt && cat probe.txt"]}'
```

**Verify:** the command runs as the computer's own user, the home folder is writable, and the output
carries no identity-lookup errors.

---

## Test 4 — A screen starts and a screenshot comes back

| Step | Action | Expected |
|------|--------|----------|
| 1 | Start a screen (see body below). | a `screenId`, `display` `2`, `state` `running` |
| 2 | Screenshot it, pasting the `screenId` (see body below). | `width` `1280`, `height` `800`, `image` holds base64 |

Start:

```bash
curl -s -X POST http://127.0.0.1:7091/computers/sandbox-manual/screens \
  -H 'Authorization: Bearer test-token' -H 'Content-Type: application/json' \
  -d '{"botId":"33333333-3333-3333-3333-333333333333"}'
```

Screenshot (replace `<screenId>` with the value from the call above):

```bash
curl -s -X POST http://127.0.0.1:7091/computers/sandbox-manual/screens/<screenId>/screenshot \
  -H 'Authorization: Bearer test-token'
```

**Verify:** the supervisor starts Xvfb, the window manager and the browser of the profile, and
captures the screen.

Clean up the computer:

```bash
curl -s -X DELETE http://127.0.0.1:7091/computers/sandbox-manual -H 'Authorization: Bearer test-token'
```

---

## Test 5 — Regression: the bot computer tools still work

The computer tools run against a test double, so they must keep passing after the provider change.

| Step | Action | Expected |
|------|--------|----------|
| 1 | `dotnet test tests/Autobots.Api.IntegrationTests --filter "FullyQualifiedName~ComputerTests"` | all pass (9 tests) |
| 2 | `dotnet test tests/Autobots.Supervisor.Tests` | all pass |

---

## Test 6 — The supervisor shows in the Aspire dashboard

| Step | Action | Expected |
|------|--------|----------|
| 1 | `aspire start` | the stack starts; `supervisor` is a resource |
| 2 | Ask a bot with a computer to run a shell command | a `sandbox-...` computer container appears under `sandboxes` |
| 3 | Open the dashboard Resources and Logs/Traces | the supervisor's metrics, logs and the `computer.exec` span show |

**Verify:** the supervisor telemetry reaches the dashboard (issue #19 acceptance).

---

## Checklist (acceptance criteria from issue)

- [ ] `src/Autobots.Supervisor` is a port of `infra/sandboxes/supervisor/src` (exec, files via exec, locks, screens, egress, limits, readiness) and publishes as a native AOT binary.
- [ ] The image builds from the AppHost with no Node supervisor.
- [ ] OpenTelemetry export is wired (logs, traces, process metrics).
- [ ] The supervisor metrics show in the dashboard.
- [ ] The computer tests pass.