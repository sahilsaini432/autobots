# AGENTS.md

Rules a check cannot hold. `dotnet build` (analyzer warnings are errors), `dotnet format --verify-no-changes`, `dotnet test` and the PR metadata job enforce the rest. Run them before you push and follow what they say.

The code is .NET 10: `src/` and `tests/`, in `Autobots.slnx`. The computer image is in `infra/sandboxes/computer`.

## Product

- Public repository: never commit secrets, `.env` files, private URLs, personal or customer data, or real production data; use fake placeholders. If private data appears, stop and alert the maintainer.
- One product: the web app (an installable PWA) and the CLI use the same API. A core workflow covers each surface or degrades safely for a stated reason.
- No hosted vendor is required to run the core product. A vendor service is welcome when it meets a general need, sits behind a provider-neutral interface (`IModelProvider` in `src/Autobots.Models`, `IMessagingProvider` in `src/Autobots.Messaging`, `ISandboxProvider` in `src/Autobots.Agent/Computers`), and stays off until configured. The public search for extensions (the MCP Registry and GitHub) is the one exception; it is on by default, and the host can turn it off. No one-off integrations with a niche company's own API. User-picked names (messaging apps, model providers, the integrations catalog) are product data in the catalogs (`MessagingCatalog`, `ModelProviders`, `IntegrationCatalog`).
- Configure providers and models through the shared connection settings and standard protocol capabilities, never provider- or model-specific environment variables.
- Lifecycle email wording never lives here, only keys and `{placeholders}` (`src/Autobots.Auth/EmailCopy.cs`).

## UI

- Admin-only UI lives only on `/admin` pages.
- Start by asking what can be removed. Show advanced capability only when relevant; no explainer text that repeats the interface. Minimal never means unexplained: a newcomer can tell what each control acts on, a picker carries a label, one job uses one kind of control, and no raw id reaches the screen. Order lists by what matters most to users.

## Architecture

- Frontends express intent and render state; the backend owns orchestration, authorization, validation, retries, recovery and provider translation.
- Work starts at once in the process that has it: never wait on a queue, worker slot, global cap or polling loop. A durable job row is only the backup: write it in the same transaction, do the work after commit, and remove it on success. Limit only the specific resource that needs it; coordinate across processes with Postgres transactions, leases and notifications. Sweeps are a slow safety net. Delivery is at-least-once, so make side effects idempotent.
- Clients never poll: read once, then read again when the server publishes a content-free signal on a narrow topic (Postgres `NOTIFY`, then SignalR) after the write commits. Reconnect, focus and foreground are the catch-up.
- Migrations must keep working with the previous release's code (it runs alongside during deploys). Add first; drop a column or table only in a later release, and make a column that will go nullable or defaulted first. Rename by add, backfill, switch, then drop. Code kept only for the previous release carries `compat-shim(after vX.Y.Z)`.
- A refusal the caller caused is a domain error extending `ClientException` (`src/Autobots.Auth`); let it propagate.
- Treat auth, secrets, sandbox boundaries, host commands and integrations as security-sensitive.
- Model-facing text lives in `*.Prompt.cs` and `*.ToolDefinition.cs`. A prompt change is a general improvement, concise, and adds nothing per-run to the cached prefix.
- Judge natural-language output with an LLM and a versioned rubric, never keywords.

## Code and tests

- Keep code simple: reuse existing primitives and one source of truth, no speculative abstractions or unused flexibility. Comment only when the code cannot explain why. Group files into topic folders.
- Add a test only for a behavior no existing test would catch breaking; call code directly instead of mocking. Tests are deterministic and offline: use the fake model and the fake computers. Integration tests start Postgres with Testcontainers.

## Pull requests

- One feature or fix per PR. Write title, description, commits and replies for a public reader: plain words, no business metrics, nothing that identifies a person, machine or account.
- Description: `## What` (plain-language), `## Why` (product reason), `## Changes` (decisions a reviewer needs, at most ~8 bullets), optional `## Risk`, `## Tested` (kinds of tests, what was not tested). Under ~350 words. For schema, UI or prompt changes, say why a smaller change would not do; quote any new user-facing copy and why it must be there. Embed a screenshot for UI changes.
- After opening a PR, follow `.agents/skills/pr-watch/SKILL.md` until CI and review bots finish. Before fixing a bot finding, decide whether the code belongs; refute wrong findings with evidence instead of adding guards, and fix real ones in one push.
- When reviewing a PR, judge it against this file and recommend removing code that does not belong.
- A new convention that a tool can check: add an analyzer rule or a test instead of prose here.
