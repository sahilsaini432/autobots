# Issue 18 — Sandbox logs and metrics in Aspire · Manual Test Plan

Each bot computer shows in the Aspire dashboard under `sandboxes`, with its console log, traces and
CPU/memory metrics. The AppHost watcher (`src/Autobots.AppHost/SandboxResourceWatcher.cs`) lists the
containers with the label `autobots.sandbox=true`; `SandboxMetrics.cs` reads the Docker stats.

> **Prerequisites**
> - Docker Desktop running.
> - .NET 10 SDK and the Aspire workload.
> - Branch `cs-port-v2` checked out at the repo root.
> - A bot that has a computer and a working model, so it can run a shell command.

---

## Setup

Start the stack. The first run builds the images and applies the schema.

```bash
aspire run
```

The dashboard opens. `sandboxes` is a resource group. The `supervisor`, `api` and `worker` run.

---

## Test 1 — The computer shows under sandboxes

| Step | Action | Expected |
|------|--------|----------|
| 1 | Ask the bot to run a shell command, such as `echo hello`. | the bot runs the command on its computer |
| 2 | Open the dashboard Resources tab, group `sandboxes`. | a resource named `sandbox-...` appears and is Running |

**Verify:** the container made for the bot shows with its state and the `autobots.*` properties.

---

## Test 2 — The console log shows the command

| Step | Action | Expected |
|------|--------|----------|
| 1 | Open the `sandbox-...` resource, Console log. | the shell tool line for the command appears |

**Verify:** the shell tool writes one line per command to the container stdout, and the dashboard
streams it.

---

## Test 3 — The trace links the run and the computer

| Step | Action | Expected |
|------|--------|----------|
| 1 | Open the dashboard Traces, find the trace of the run. | the `run` span, the `sandbox.shell` tool span and the `computer.exec` span are in one trace |

**Verify:** the api run span links to the supervisor exec span, because the provider HTTP client
carries the traceparent.

---

## Test 4 — Metrics show CPU and memory

| Step | Action | Expected |
|------|--------|----------|
| 1 | Open the `sandbox-...` resource, Metrics (or the dashboard metrics view). | `container.cpu.utilization` and `container.memory.usage` show values |

**Verify:** `SandboxMetrics` reads the Docker stats of the running container and sends them with the
container name as the service name.

---

## Test 5 — Regression: the stack and the computer tools still work

| Step | Action | Expected |
|------|--------|----------|
| 1 | `dotnet test tests/Autobots.Api.IntegrationTests --filter "FullyQualifiedName~ComputerTests"` | all pass |
| 2 | Ask the bot to read and write a file. | the file tools work and the computer keeps its workspace |

---

## Checklist (acceptance criteria from issue)

- [ ] The watcher shows every computer with the label `autobots.sandbox=true` under `sandboxes`.
- [ ] The resource name is `sandbox-<bot-slug>-<id>` (or `sandbox-team-<id>`) with bot properties.
- [ ] The AppHost gives the OTLP settings and the provider puts them in each container.
- [ ] Console logs show the commands the bot ran.
- [ ] Traces show the api run span and the computer exec span in one trace.
- [ ] Metrics show CPU and memory for the container.