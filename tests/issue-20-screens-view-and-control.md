# Issue 20 — Screens: see and control the bot's desktop · Manual Test Plan

A person can see and drive the screen of a bot from the web app (PWA). The stream runs through
x11vnc and websockify inside the container. The supervisor starts the transports and publishes the
gateway port. The web app proxies the screen routes through a sealed capability token. The api
holds the capability secret and the control leases.

> **Prerequisites**
> - Docker Desktop running.
> - .NET 10 SDK and the .NET Aspire workload.
> - Branch `cs-port-v2` checked out at the repo root.
> - The computer image builds: `docker build -t autobots-computer-test infra/sandboxes/computer`
>   (the AppHost builds it for the end-to-end test).

---

## Automated coverage (run these first)

| Step | Action | Expected |
|------|--------|----------|
| 1 | `dotnet test tests/Autobots.Api.IntegrationTests --filter "FullyQualifiedName~ScreenTests"` | all pass (3 tests): the view URL maps through the internal check, a tampered token is refused, one account controls and another is refused, an expired lease fails closed |
| 2 | `dotnet test tests/Autobots.Web.Tests --filter "FullyQualifiedName~ScreenPagesTests"` | all pass (6 tests): the page shows the screen and the buttons, control renews, a missing screen shows the error, take control and release call the api |
| 3 | `dotnet test tests/Autobots.Supervisor.Tests` | all pass, including the screen script tests |
| 4 | `dotnet test tests/Autobots.Api.IntegrationTests --filter "FullyQualifiedName~ComputerTests"` | all pass (regression: the computer tools still work) |

---

## Test 1 — The supervisor puts a screen into view and into control

Run the supervisor against the test image, then drive the mode endpoint. Keep the supervisor running
in one terminal.

```bash
SANDBOX_SUPERVISOR_TOKEN=test-token Sandbox__Image=autobots-computer-test \
  dotnet run --project src/Autobots.Supervisor
```

In a second terminal, make a computer and a screen:

```bash
curl -s -X POST http://127.0.0.1:7091/computers \
  -H 'Authorization: Bearer test-token' -H 'Content-Type: application/json' \
  -d '{"computerId":"11111111-1111-1111-1111-111111111111","spaceId":"22222222-2222-2222-2222-222222222222","botId":null,"name":"sandbox-manual","scope":"private"}'

curl -s -X POST http://127.0.0.1:7091/computers/sandbox-manual/screens \
  -H 'Authorization: Bearer test-token' -H 'Content-Type: application/json' \
  -d '{"botId":"33333333-3333-3333-3333-333333333333"}'
```

Put the screen into control (replace `<screenId>`), then give it back:

```bash
curl -s -X POST http://127.0.0.1:7091/computers/sandbox-manual/screens/<screenId>/mode \
  -H 'Authorization: Bearer test-token' -H 'Content-Type: application/json' \
  -d '{"interactive":true,"controlToken":"test-control-token"}'

curl -s -X POST http://127.0.0.1:7091/computers/sandbox-manual/screens/<screenId>/mode \
  -H 'Authorization: Bearer test-token' -H 'Content-Type: application/json' \
  -d '{"interactive":false,"controlToken":"test-control-token"}'
```

| Step | Action | Expected |
|------|--------|----------|
| 1 | Control request | a `url` with `/embed.html?path=websockify?token=test-control-token` |
| 2 | A view request with no control token while a control runs | a view `url`, and the control keeps running (the view does not end it) |
| 3 | Give-back request with the matching token | a view `url`, and the control stops |

**Verify:** the supervisor starts the view and control transports, and a view without a token never
ends a control that runs.

Clean up:

```bash
curl -s -X DELETE http://127.0.0.1:7091/computers/sandbox-manual -H 'Authorization: Bearer test-token'
```

---

## Test 2 — The internal target check refuses a bad capability

With the api reachable (or via the integration fixture), the internal check `/api/internal/screen-target`
opens a capability path and maps it to a gateway URL. It refuses fail closed.

| Step | Action | Expected |
|------|--------|----------|
| 1 | A valid view path with the bearer secret | `200` and a `url` for the gateway |
| 2 | The same path with one character of the token changed | `403` |
| 3 | No bearer secret | `401` |
| 4 | A control path after the lease is gone | `403` |

These are covered by `ScreenTests`; the table records the behaviour for a manual check against a
running api.

---

## Test 3 — End to end: see and control the screen from the PWA

This is the acceptance flow from the issue.

| Step | Action | Expected |
|------|--------|----------|
| 1 | `aspire start`, wait for the stack | `web`, `api`, `worker`, `supervisor`, `postgres` are resources |
| 2 | Sign in, create a bot, open the bot settings, open **Screen** | the screen page loads and the iframe shows the bot's desktop |
| 3 | Ask the bot in a chat to open a web site | the bot's browser navigates; the screen page updates live |
| 4 | Click **Take control** | the iframe switches to control; the mouse moves when you move it |
| 5 | Click a link in the browser | the page navigates; the bot can see the new page (ask it to screenshot or describe the screen) |
| 6 | Click **Give back** | the iframe returns to view; the bot drives the screen again |
| 7 | Open the screen page in a second browser as another account, click **Take control** | the refusal "Another person is controlling this screen." shows |

**Verify:** a person sees the live screen, takes control, drives it, gives it back, and one account
holds the screen at a time.

---

## Checklist (acceptance criteria from issue)

- [ ] A person can see the bot's desktop in the PWA and it changes live.
- [ ] A person can take control, click, and give back; the bot sees the new page.
- [ ] One account holds a computer screen at a time; a second account is refused.
- [ ] The browser never sees the VNC token; the capability token is sealed and expires.
- [ ] A closed page ends its lease; a worker expires leases it stops renewing.
- [ ] The screen tools (screenshot, click, type, scroll) and the computer-use role still work.