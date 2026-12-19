# Issue 21 — Computer panel in chat and interactive shell · Manual Test Plan

The chat page shows the screen of the bot computer in a panel. The screen page has a Shell tab:
an interactive shell in the workspace of the computer, for the person who holds the control lease.

> **Prerequisites**
> - Docker Desktop running.
> - .NET 10 SDK and the .NET Aspire workload.
> - Branch `cs-port-v2` checked out at the repo root.
> - The computer image builds: `docker build -t autobots-computer-test infra/sandboxes/computer`

---

## Automated coverage (run these first)

| Step | Action | Expected |
|------|--------|----------|
| 1 | `dotnet test tests/Autobots.Api.IntegrationTests --filter-class "*ScreenTests"` | all pass: a url request with `wake=false` gives 204 and starts nothing; a shell needs the lease; its path stops with the lease |
| 2 | `dotnet test tests/Autobots.Web.Tests` | all pass: the panel and the Shell tab render, and the embedded thread page has no panel |
| 3 | `dotnet test tests/Autobots.Supervisor.Tests` | all pass: the terminal script exits 75 on a wrong token, and a give back stops the shells |

---

## Test 1 — The panel never starts a computer

1. Start the AppHost. Sign in. Make a bot and open a chat with it. The computer is off.
2. **Expected:** the panel says "The computer is off." with an "Open" link. `docker ps` shows no computer.
3. Ask the bot to open a web page in its browser. Reload the chat.
4. **Expected:** the panel shows the live screen, view only. On a window wider than 80 rem it sits on the right of the chat.

## Test 2 — The Shell tab

1. Click "Open" in the panel, then the Shell tab. **Expected:** an "Open shell" button.
2. Click it. **Expected:** the page returns to the Shell tab with a prompt in the workspace folder.
3. Run `pwd`, `ls`, `top`. Resize the window and run `stty size`. **Expected:** the size follows the window.
4. Open the Shell tab in a second browser tab. **Expected:** it gets its own shell.

## Test 3 — The shell ends with the control

1. On the Screen tab, click "Give back", then open the Shell tab again.
2. **Expected:** the open shell prints `[closed]` or a reconnect, then "Take control first." It does not come back.
3. Take control again and set the lease to expire (`ScreenLeaseExpirer`). **Expected:** the shell ends in the same way.
