## Messaging notices
_Branch: messaging-apps · 2026-12-23_

**Decisions**
- **One notice per wait or failure:** `DeliverAsync` checks only the newest run of a conversation. A run that waits for an approval or a run that has failed gives one notice. `messaging_conversations.noticed_at` holds the `UpdatedAt` time of the last run that caused a notice.
- **Approval text:** "I need your approval to use `tool`. Open Autobots to decide." The bot names each pending tool once, in backticks, and joins the names with ", ".
- **Failure text:** "I could not finish the reply. Open Autobots to see the error."
- **Notice text:** The notice contains no error text and no tool arguments, because they can contain private data.
- **Approval stays in Autobots:** All people who talk to the bot share the rights of one account, so the bot gives no approval action in Discord or Teams.

**Out of scope**
- Approval from Discord or Teams.

## Teams bots
_Branch: messaging-apps · 2026-12-23_

**Decisions**
- **One Teams bot for each Autobots bot:** each Autobots bot needs its own Teams app
- **Socket mode:** the connection runs outbound, so the server needs no public address and no webhook
- **Library:** `Microsoft.Teams.Apps` for socket mode
- **One small host for each connection:** the package refuses socket mode next to a web server
- **Direct token request before the socket:** the package needs about 22 seconds to report a wrong secret
- **Three credential fields:** client ID, client secret and tenant ID, stored encrypted as one credential
- **Reply address:** Teams gives a service URL, and the relay saves the newest one in `messaging_conversations.reply_address`
- **Conversation rules:** a personal chat is one conversation; in a group chat or a channel the bot answers on a mention; each channel thread is one conversation; replies split at 20,000 characters

**Out of scope**
- Autobots groups do not show in Teams or Discord.
- Files from Teams. The bot does not read files from Teams.
- Socket mode for an existing bot. Only a new bot can use it.

## Bot groups
_Branch: messaging-apps · 2026-12-23_

**Decisions**
- **A group has at least two bots of one space and one lead:** the name has at most 80 characters and is unique in the space, without case
- **A group chat has a group and no single bot:** each piece of work gets its own chat, and the group cannot see the chat that opened it
- **A tag `@Name` starts the tagged bots:** with no tag, the lead answers a person, and the lead or the first other member answers a handoff
- **An answer returns to the bot that asked:** a tag records the asker in `asked_by`; a no-tag answer starts the bots in `asked_by` and clears the list
- **A busy bot gets no second run:** dispatch sets `nudged` and adds the asker to `asked_by`, and the run does one more turn
- **A chain stops at 100 replies:** the count covers runs after the last message from a person, and a system message tells the person to continue
- **The tool `post_to_group` opens a new group chat:** the caller gets no answer there, and the work continues in the new chat
- **The lock order is thread row, then run rows:** `AsksFirst` always asks in a group chat, and no setting turns it off there

**Out of scope**
- Group chats in Discord or Teams, and group chats in the CLI, where `chat` follows one reply of one bot.
- Shared files between computers. Bots share pages and repositories.

## Install from the chat
_Branch: bot-installs · 2026-12-22_

**Decisions**
- **Three tools:** `find_extensions` reads only, and `install_skill` and `install_mcp_server` install for the bot
- **Both installs ask first by default:** `AsksFirst` is true for each, and a messaging chat always asks
- **The approval card shows the full source:** the card names the source, the address or the command with all arguments, and the secret names, never a cut text
- **Secrets by name:** `headers` and `env` take secret names of the bot, never values
- **Test before the install stays:** a failed test removes the new row, and a sign-in need returns the sign-in page
- **The tool list reloads after an install:** both installs set `ToolsChanged`, so the run sees the new tools at once
- **Public search stays on by default:** the MCP Registry and GitHub search run until the host turns them off

**Out of scope**
- Automatic updates of installed skills and servers, and an editor for a saved skill.

## MCP servers on the bot computer
_Branch: bot-mcp · 2026-12-22_

**Decisions**
- **A third transport, `computer`:** the server program runs in the computer of a bot; `Mcp:AllowStdio` does not gate it
- **The bridge is one process per server:** `mcp-bridge.py` runs detached in the computer and stops after 10 minutes without use
- **The config holds variable names, not values:** each entry reads `AUTOBOTS_MCP_<SERVER>_<KEY>`; only the shell of a bot that has the server gets these variables
- **Output hides the values:** the bridge and the shell tool redact the env values before the text reaches the model
- **The tool list lives in `integrations.tools`:** the first run or a test loads it; a page view never starts a computer
- **Taken names stay taken:** a slug that a person uses goes into `computers.taken_names`; the next slug gets a number
- **The OpenCode service stops on a config change:** the script runs `opencode service stop` only when one service process runs alone

**Out of scope**
- Sign-in (OAuth) for these servers, and a way to keep a secret in the command or the args of a server.

## Skills on the bot computer
_Branch: bot-skills · 2026-12-22_

**Decisions**
- **The server writes the skills, not the model:** a zip, a folder and a GitHub repo all give the same result
- **One hash instead of a job queue:** `computers.setup_hash` holds the SHA256 of the wanted skill list
- **The real folder is `~/.agents/skills`:** the Copilot CLI and OpenCode read it; Claude Code gets a link
- **The script runs as a command:** a command goes through `ISandboxProvider`, so every provider and old image works
- **No new storage:** the skill files stay in the `skills.files` JSON column; binary files store as base64
- **The manifest protects a person's files:** the script changes and removes only the items of `~/.autobots/setup.json`
- **A skill with an existing name is skipped:** install keeps the old skill; delete it first to replace it

**Out of scope**
- An editor for a saved skill, private GitHub repositories, and automatic updates.

## Issue #30 - Remove the TypeScript code
_Branch: cs-port-v2 · 2026-12-16_

**Decisions**
- **Delete:** `apps/`, `packages/`, the TypeScript supervisor (`infra/sandboxes/supervisor`), the TypeScript deploy files (`infra/compose`, `infra/updater`, `infra/railway`, `infra/render`, `infra/preview`, `infra/cloud-init`, `infra/systemd`, `railway.json`, `render.yaml`), the pnpm, turbo, biome, vitest, lingui and TypeScript configs, `patches/`, `.env.example`, the TypeScript examples, and the scripts of the TypeScript checks
- **Computer image:** stays. Its two `.d.ts` files only gave types to the TypeScript web app, so they go too; the image needs no TypeScript
- **Workflows:** `dotnet.yml` stays. `pr-metadata.yml` stays with its one plain Node script, because the PR rules still apply. `publish-server-image.yml` builds the computer image only; the .NET images come from `infra/deploy/build-images.sh`
- **Docs:** `docs/dotnet/*` moves up to `docs/`; the TypeScript docs go. `docs/self-host.md` is the .NET guide already · `docs/`
- **Agent skills:** the skills for the TypeScript tooling and UI go (`translate`, `prune-tests`, `composio`, `ui-before-after`, `release`, `ui-design`); `pr-watch` stays without its TypeScript test. The UI principles stay in AGENTS.md
- **AGENTS.md:** the .NET rules become the only rules; the product, UI and architecture principles stay, with .NET paths
- **Local folders:** `node_modules/` and `.turbo/` are not in git. This change does not touch them on disk

**During implementation**
- **Extra deletions:** `infra/sandboxes/desktop`, `infra/sandboxes/protected-browser`, `.github/scripts`, `SETUP_PROMPT.md` and `DESIGN.md` serve only the TypeScript stack, so they go too
- **Egress script:** `restrict-computer-egress.sh` keyed on per-computer bridges that only the TypeScript supervisor made, so it cannot apply to the .NET supervisor. It is not kept. `docs/computers.md` and `SECURITY.md` now say what the egress setting does
- **CHANGELOG:** stays as history, with a note that its doc links are in the git history
- **Ignore rules:** `node_modules` and `.turbo` stay in `.gitignore`, because old checkouts still have them on disk. The generated Prisma client in `packages/db` is no longer ignored and shows as untracked; delete that folder by hand
- **CI:** `dotnet.yml` now runs on every pull request, not only on pull requests to `cs-port`, because it is the only build check left · `.github/workflows/dotnet.yml`
- **pr-watch:** the Playwright screenshot gallery was TypeScript CI, so `pr-screenshots` and its text go

**Out of scope**
- A rewrite of the product docs (`PRODUCT.md`, `VISION.md`) and the review bot configs.

## Issue #29 - Self-host and deploy
_Branch: cs-port-v2 · 2026-12-16_

**Decisions**
- **One AppHost, two modes:** `dotnet run` on the AppHost is the self-host mode (the sandbox view stays); `aspire publish` uses the same AppHost in publish mode. `Deploy:Target` picks `compose` (default) or `kubernetes` — one compute environment for each publish keeps every resource on one target · `src/Autobots.AppHost/Deploy.cs`
- **Ports in containers:** in publish mode each project gets one HTTP endpoint on port 8080 with `ASPNETCORE_URLS=http://+:8080`, in place of the loopback URL of run mode · `src/Autobots.AppHost/AppHost.cs`
- **Secrets:** the supervisor token and the screen proxy secret become secret parameters in publish mode, so no secret goes into the published files
- **Public address:** a `public-host` parameter sets the passkey domain, the passkey origin and the MCP OAuth return address
- **Compose computers:** the supervisor container mounts the Docker socket and runs as root (the socket is root access already). Computers join the compose network, and the screen address becomes `http://<computer>:<port>` on that network — the loopback port of run mode is not reachable from other containers · new `Sandbox:Network` setting in `src/Autobots.Supervisor/SupervisorOptions.cs`
- **Kubernetes computers:** no supervisor; api and worker use the Kubernetes provider with their own namespace. The chart gets a ServiceAccount, a Role (pods, pods/exec, pods/log, persistentvolumeclaims) and a RoleBinding
- **Computer image:** a `computer-image` parameter. The self-hoster builds it from `infra/sandboxes/computer` and pushes it where the cluster can pull it — a Dockerfile resource would become a running service in compose
- **DATA_DIR:** one volume at `/data` for api and worker: a named compose volume, or a ReadWriteMany PVC in Kubernetes (api and worker can run on different nodes)
- **Dashboard:** both publishers add the standalone Aspire dashboard, and the services send their telemetry to it
- **Backup:** `infra/backup/backup.sh` and `restore.sh` for compose: `pg_dump -Fc` and a tar of the data volume, with a time stamp. The Kubernetes steps are in the docs
- **Docs:** `docs/self-host.md` and `README.md` describe the .NET stack only

**During implementation**
- **Compose network name:** the compose publisher adds a network named `aspire`, so with the project name `autobots` Docker calls it `autobots_aspire`. The supervisor gets that name · `src/Autobots.AppHost/Deploy.cs`
- **Loopback ports:** the compose file binds the web app to `127.0.0.1:8080` and the dashboard to `127.0.0.1:18888`. The publisher maps no host port for the web app, and the dashboard port was open on all addresses
- **Postgres volume name:** publish mode names the volume `autobots-postgres`. The default name has a hash of the checkout path, so a publish from another folder would point at an empty volume
- **Supervisor token only for compose:** a parameter that the chart does not use still makes the publisher wait for a value, so the token exists only when the supervisor does
- **Namespace:** an empty `Sandbox:Kubernetes:Namespace` now means the namespace of the pod (from the in-cluster config), else `default` · `src/Autobots.Agent/AgentExtensions.cs`
- **Images:** `infra/deploy/build-images.sh` builds the service images with `dotnet publish -t:PublishContainer` and the computer image with Docker; no Dockerfile for each service is necessary
- **AppHost config:** the Aspire CLI wrote `src/Autobots.AppHost/aspire.config.json`, which points the CLI at the AppHost. It stays, so `aspire publish` works in that folder
- **Checks done:** `aspire publish` output for compose and Kubernetes was read and checked; a container build of the migrator worked. A full deploy on a clean VM was not run here

**Out of scope**
- TLS termination (the docs show a reverse proxy), S3 storage, a managed Postgres setup, image publishing to a registry.

## Issue #28 - CLI
_Branch: cs-port-v2 · 2026-12-16_

**Decisions**
- **Project:** `src/Autobots.Cli` with `System.CommandLine` 3; the program name is `autobots`. Commands: `login`, `logout`, `bots`, `chat` · `src/Autobots.Cli/Program.cs`
- **Server address:** the CLI talks to the web app address, the only public one. The web app forwards `/api/*` to the API only when the request has an `Authorization` header, and it removes cookies — a browser page on another site cannot use the cookie session through this route · `src/Autobots.Web/Program.cs`
- **Device code route:** `/api/auth/device/*` needs no header, so the web app also forwards it, without cookies
- **Credential:** the CLI keeps one API key in `~/.autobots/cli.json`, readable only by the user on Linux and macOS. `login` reads a key from a hidden prompt or from standard input, never from an argument — an argument stays in the shell history
- **Device code:** `login --device` shows a code; the person enters it at `/device` in the web app and allows it; the API makes an API key named "CLI" and gives it to the waiting CLI once. New table `device_logins` (hash of the device code, user code, state, protected key, expiry), additive migration · `src/Autobots.Api/Devices/DeviceLoginEndpoints.cs`
- **No polling:** the CLI waits in one request that the API holds until a signal says the code was allowed or denied (at most 50 seconds, then the CLI asks again). The API signal listener completes the waiting request
- **Stream:** `chat` sends the message, joins the thread topic on the SignalR hub with the API key, and on each signal reads the messages after its own and prints the new text. It ends when the run completes, fails or waits for an approval · `src/Autobots.Cli/ChatCommand.cs`
- **Bot name:** `chat <bot>` finds the bot by name, without case, in the spaces of the account; two bots with the same name need `--space`
- **Ctrl+C:** stops the run on the server, then exits

**During implementation**
- **Wait primitive:** `SignalListener.NextAsync(topic, timeout)` lets a request in the API wait for a signal of the same Postgres channel. It also wakes after a lost connection, so the caller reads the state again · `src/Autobots.Api/Chats/ChatSignals.cs`
- **One-time key:** the token request reads and deletes the allowed row in one `DELETE ... RETURNING`, so two requests with the same device code cannot both get the key
- **Device route filter:** the web app forwards only `start` and `token` without a header (a route constraint). `decide` goes through the web page and its antiforgery check · `src/Autobots.Web/Program.cs`
- **Exit codes:** `chat` returns 0 (done), 1 (failed), 2 (waits for an approval) and 130 (stopped), so a script can tell them apart · `src/Autobots.Cli/ChatCommand.cs`
- **Server address in the device step:** the CLI shows `<server>/device`, because the server address is the web app. No new setting is necessary

**Out of scope**
- Attachments, approvals from the terminal, a full-screen chat UI, packaging as a dotnet tool.

## Issue #27 - Admin area
_Branch: cs-port-v2 · 2026-12-16_

**Decisions**
- **Who is an admin:** `accounts.is_admin` is the one source. The first account of an install gets it at sign-up; an admin can grant it to others — the .NET port has no email check yet, so an email allow-list (as in the TypeScript code) would let anyone claim an admin email · `src/Autobots.Data/Persistence/FirstAdmin.cs`
- **First admin race:** the sign-up takes a transaction-level advisory lock before it checks for an admin, so two first sign-ups at the same time do not both become admin
- **Policy:** new `install-admin` policy. Its handler reads `is_admin` from the database on each request, so a revoke works at once · `src/Autobots.Auth/Admin/AdminAuthorization.cs`
- **Lockout guard:** an admin cannot remove their own admin right — an install always keeps one admin
- **API:** `/api/admin/accounts`, `/spaces`, `/runs`, `/computers`, `/experiments`. Lists show the newest 200 rows; accounts and spaces take a search text · `src/Autobots.Api/Admin/AdminEndpoints.cs`
- **Actions:** grant or remove admin, and turn an experiment on or off. Runs and computers are read-only — a stop from the admin page would skip the owner's view of the run
- **Web:** `/admin` pages only, one page with a tab for each list. A normal account gets 403. Settings shows an "Admin" link to admins only · `src/Autobots.Web/Controllers/AdminController.cs`
- **No raw ids:** lists show emails, names, bot and space names, states and times

**During implementation**
- **Existing installs:** the migrator also runs the first-admin rule after the migrations, so an install that had accounts before this change gets its oldest account as admin · `src/Autobots.Data.Migrator/Program.cs`
- **Rule location:** the first-admin rule lives in Data (`FirstAdmin`), because both the migrator and sign-up use it · `src/Autobots.Data/Persistence/FirstAdmin.cs`
- **Web account info:** `AccountInfo` got an optional `IsAdmin`, read from `/api/me`, which already returned it · `src/Autobots.Web/Services/IApiClient.cs`
- **Lists:** a list is a server query with subqueries for names and counts, no paging — 200 rows are enough to find a problem; search narrows the rest

**Out of scope**
- Delete or suspend an account, stop a run or a computer from the admin page, audit log.

## Issue #26 - Push notifications and offline use
_Branch: cs-port-v2 · 2026-12-16_

**Decisions**
- **Push protocol:** standard Web Push with VAPID through `Lib.Net.Http.WebPush` — works with every browser push service, no vendor account · `src/Autobots.Agent/Push/PushSender.cs`
- **VAPID keys:** made once on first use and kept in a one-row table, the private key under Data Protection — self-host needs no key setup; a race between two processes keeps the first row · `src/Autobots.Data/Entities/Push.cs`
- **Subscriptions:** new table `push_subscriptions` (account, endpoint unique, p256dh, auth). A second subscribe of the same endpoint moves it to the account that is signed in now · additive migration
- **Settings per space:** new table `notification_settings` (account, space, replies, approvals, routines). No row means all on · additive migration
- **Triggers:** the run executor sends after the commit that completes a run (reply, or routine result when the thread has a routine) and after the commit that parks a run for an approval — work starts at once, no queue
- **Push failures:** best effort with a short timeout. A 404 or 410 answer deletes the subscription; other errors are logged — a lost push is not a lost reply
- **Endpoint guard:** a push endpoint must be `https`, and the push client uses the same public-address guard as `web_fetch` — the server posts to a URL that a client gave
- **Payload:** title, a short body (at most 140 characters of the reply) and the chat path. The service worker does not show a push when the chat is open and focused · `src/Autobots.Web/wwwroot/sw.js`
- **Offline reading:** the service worker keeps the last 20 chat pages and the chat list in a page cache, network first. Sign-out deletes the cache and the push subscription of the device · `src/Autobots.Web/wwwroot/js/app.js`
- **Web UI:** a "Notifications" section in Settings: one button for this device, three switches for the current space

**During implementation**
- **Library:** `Lib.Net.Http.WebPush` 3.3.1 brings `Portable.BouncyCastle` 1.8.1.3 for the payload encryption. The Agent project holds it, because the run executor sends the push · `Directory.Packages.props`
- **Push client:** the sender gives its own `HttpClient` from `WebFetchTool.CreatePublicClient` to `PushServiceClient`, with a 10-second timeout and no retry on 429 — a run does not wait long for a push · `src/Autobots.Agent/Push/PushSender.cs`
- **Key check:** the API decodes `p256dh` (65 bytes) and `auth` (16 bytes) before it saves a subscription, so a bad row cannot fail every later push of the account · `src/Autobots.Api/Push/PushEndpoints.cs`
- **Routine kind:** the routine id is on the run, not on the thread, so the reply note reads it from the run · `src/Autobots.Agent/Push/RunNotifications.cs`
- **Device state:** the Settings page sends the subscription of the browser again on each visit, so the server row follows the account that is signed in · `src/Autobots.Web/wwwroot/js/push.js`

**Tradeoffs accepted**
- A browser can show its own "updated in the background" note when the worker skips a push for an open chat. This is rare, and better than a push for the chat that the person reads.

**Out of scope**
- Native mobile push (Expo), email notifications, quiet hours, a push for each tool call.

## Issue #24 - Pages and file storage
_Branch: cs-port-v2 · 2026-12-16_

**Decisions**
- **Object store:** `IObjectStore` (put, open, delete, list, delete by prefix) with `DiskObjectStore` under `DATA_DIR`. The keys are paths such as `pages/<id>/pictures/<name>.webp`. S3 is a later provider of the same interface · `src/Autobots.Data/Storage/`
- **Attachments:** `AttachmentStore` uses the object store with the key `attachments/<space>/<id>`. The disk layout does not change, so files that exist stay readable · `src/Autobots.Api/Chats/AttachmentStore.cs`
- **Page format:** Markdown. A fenced `chart` block holds a small JSON chart spec, and a fenced `mermaid` block holds a diagram. A picture is `![text](picture:<name>)`. The server renders the Markdown with raw HTML off; the client draws the charts (own SVG code) and the diagrams (Mermaid, served from `wwwroot`) · `src/Autobots.Web/Services/PageMarkdown.cs`, `src/Autobots.Web/wwwroot/js/pages.js`
- **Page owner:** add `account_id` and `thread_id` to `pages` (additive migration). A page belongs to the person of the chat that made it, like the chat. Other people see it only through its share link · `src/Autobots.Data/Entities/Bots.cs`
- **Tools:** `page_create`, `page_update` (a new version of the same page), `page_read` and `page_picture` · `src/Autobots.Agent/Pages/`
- **Pictures:** `page_picture` takes a web address or a file on the bot computer, and stores a still WebP of at most 1600 px. A page holds at most 24 pictures. SkiaSharp (MIT) encodes the WebP · `src/Autobots.Agent/Pages/PagePictures.cs`
- **Share:** a random share token turns on the public link `/p/<token>`. The owner turns it off again · `src/Autobots.Api/Pages/`
- **PWA:** a page card in the chat for each `page_create` and `page_update` call, and a full-screen page view with the chat below. The page view reloads on the content-free signal of the chat · `src/Autobots.Web/Controllers/PagesController.cs`, `src/Autobots.Web/Views/Pages/`

**During implementation**
- **Attachment size check:** the upload goes to a buffer of at most 25 MB plus one byte before it reaches the store, so a file that is too large never gets written · `src/Autobots.Api/Chats/AttachmentStore.cs`
- **Picture fetch guard:** `page_picture` uses the same public-address guard as `web_fetch`. The guard moved into `WebFetchTool.CreatePublicClient`, so both tools share it · `src/Autobots.Agent/Tools/WebFetch.cs`
- **Binary file read:** a computer file goes through `base64` in an exec command, with a size check first. Every provider gets it, as for the text file tools · `src/Autobots.Agent/Computers/SandboxFiles.cs`
- **Version numbers:** an update locks the page row (`FOR UPDATE`) in a transaction under the retry strategy, so two updates at the same time get two version numbers · `src/Autobots.Agent/Pages/PageStore.cs`
- **Chat below the page:** the page view shows the chat in a same-origin frame (`/chats/<id>?embed=true`, without the bar of the app). The chat keeps its own live updates and composer · `src/Autobots.Web/Views/Pages/Show.cshtml`, `src/Autobots.Web/Views/Shared/_Layout.cshtml`
- **Page card:** the card reads the page id from the result text of the page tool (`Saved page <id> ...`). No new block type is necessary · `src/Autobots.Web/Services/PageMarkdown.cs`
- **Mermaid:** version 11 is copied into `wwwroot/lib/mermaid` with its MIT license. It loads only when a page has a diagram, and runs with `securityLevel: strict` · `src/Autobots.Web/wwwroot/js/pages.js`

**Tradeoffs accepted**
- The Mermaid file is 3.5 MB in the repository. It is not fetched from a CDN, so the app works offline and with no outside host.

**Out of scope**
- S3, PDF download, sharing with specific people, comments and review, page ticks and notes, rename and pin.

## Issue #23 - Skills and memory
_Branch: cs-port-v2 · 2026-12-16_

**Decisions**
- **Memory store:** keep the `memory_entries` table. A fact has a bot (bot memory) or no bot (shared memory of the space) · `src/Autobots.Data/Entities/Bots.cs`
- **Memory tools:** `memory_write` (with scope `bot` or `space`), `memory_search` (Postgres full-text search with the `simple` configuration, then a text match), `memory_forget` (by the exact text of the fact) · `src/Autobots.Agent/Tools/MemoryTools.cs`
- **Recall:** the run adds the newest saved facts of the bot and the space (at most 50) as a system message after the instructions. The list changes only when the facts change, so the cached prefix stays stable between runs · `src/Autobots.Agent/MemoryPrompts.Prompt.cs`, `src/Autobots.Agent/RunExecutor.cs`
- **Skill data:** add `description` to `skills` (additive migration). A skill has a name, a description of when to use it, instructions and text files · `src/Autobots.Data/Entities/Bots.cs`
- **Skill load:** a bot tool source gives the tool `load_skill` only to a bot with attached skills. Its description lists the skills by name and description, and the call returns the instructions and the files. The chat shows the call, so a person sees which skill loaded · `src/Autobots.Agent/Tools/SkillTools.cs`
- **API:** `/api/spaces/{id}/memory` (list, add, delete) and `/api/spaces/{id}/skills` (list, create, delete) and `/api/spaces/{id}/bots/{botId}/skills/{skillId}` (attach, detach). Space members can use them, as for chats · `src/Autobots.Api/Memory/`, `src/Autobots.Api/Skills/`
- **PWA:** a Memory page (shared facts and the facts of each bot, add and delete) and a Skills page (add with files, attach to bots, delete) · `src/Autobots.Web/Controllers/MemoryController.cs`, `src/Autobots.Web/Controllers/SkillsController.cs`

**During implementation**
- **Tool name:** `memory_read` becomes `memory_search` with a required `query`. The newest facts are already in the recall message, so a list of all facts has no use · `src/Autobots.Agent/Tools/Memory.ToolDefinition.cs`
- **LIKE escape:** one shared helper escapes the wildcards for `ILIKE`. The memory search, the forget, the skill names and the integration names use it · `src/Autobots.Data/Persistence/LikePattern.cs`
- **Skill files:** the web app reads each uploaded file as text (at most 100 KB) and sends it in the JSON body. The API stores the files in the `files` column; no file storage is necessary · `src/Autobots.Web/Controllers/SkillsController.cs`
- **Web API helper:** the new clients share one helper for the cookie session and the error text, instead of a copy in each client · `src/Autobots.Web/Services/ApiCalls.cs`

**Out of scope**
- Memory providers (Supermemory, Honcho and others), recall by meaning and the open work list.
- Skills from GitHub or plugins, `/` to pick a skill in the composer, and teach a task by showing it.

## Issue #21 - Kubernetes computer
_Branch: cs-port-v2 · 2026-12-16_

**Decisions**
- **Provider placement:** the Kubernetes provider is an in-process client of the cluster in the api and the worker, not a supervisor backend. A cluster has its own API and its own access control, so no host daemon is necessary · `src/Autobots.Agent/Computers/Kubernetes/KubernetesSandboxProvider.cs`
- **Pod and volume:** one pod per computer with the computer name, and one persistent volume claim `<name>-workspace` mounted at `/home/autobots`. Stop and delete remove the pod; the claim stays, as the Docker volume stays · `src/Autobots.Agent/Computers/Kubernetes/KubernetesSandboxProvider.cs`
- **Exec and files:** `NamespacedPodExecAsync` over the WebSocket of the cluster. Files use the exec commands of `SandboxFiles`, so the file tools work with no new code · `src/Autobots.Agent/Computers/Kubernetes/KubernetesSandboxProvider.cs`
- **Screen port:** the pod declares the gateway port 6080 with the name `screen`. The screen tools and the screen viewer stay on the Docker provider (see Out of scope) · `src/Autobots.Agent/Computers/Kubernetes/KubernetesSandboxProvider.cs`
- **More than one provider:** `SandboxHost` holds every configured provider and a default. A computer row keeps its `kind`, so each call goes to the provider of the computer · `src/Autobots.Agent/Computers/ComputerService.cs`
- **Provider per space:** new nullable column `spaces.computer_provider` (additive migration). Null means the default of the server. A space admin picks the provider on the settings page · `src/Autobots.Data/Entities/Accounts.cs`, `src/Autobots.Api/Computers/`
- **Switch of provider:** a private computer of another kind is deleted and made again with the space provider at the next tool call. Team computers keep their kind · `src/Autobots.Agent/Computers/ComputerService.cs`
- **Delete a computer:** new route `DELETE /api/spaces/{id}/bots/{botId}/computer` and a button on the bot settings page. The workspace stays · `src/Autobots.Api/Computers/ComputerEndpoints.cs`
- **Watcher:** the AppHost shows pods with label `autobots.sandbox=true` under `sandboxes`, with state and pod logs, when Kubernetes is on · `src/Autobots.AppHost/KubernetesSandboxWatcher.cs`
- **Configuration:** `Sandbox:Kubernetes:Enabled`, `Namespace`, `Image`, `StorageSize`, `StorageClass`. The AppHost turns it on with `Sandbox:Kubernetes:Enabled=true` and gives the computer image it built · `src/Autobots.AppHost/AppHost.cs`

**During implementation**
- **Pod volume access:** the pod sets `fsGroup: 1000`, the group of the computer user. A new claim is root-owned, and a Docker volume takes the owner of the image home instead · `src/Autobots.Agent/Computers/Kubernetes/KubernetesSandboxProvider.cs`
- **Pod start wait:** the provider reads the pod, then watches it from that version until it runs. A pull or start error stops the wait at once with the reason · `src/Autobots.Agent/Computers/Kubernetes/KubernetesSandboxProvider.cs`
- **Exec environment:** the exec API takes no environment, so the provider puts `env K=V` before the program · `src/Autobots.Agent/Computers/Kubernetes/KubernetesSandboxProvider.cs`
- **Screen tools:** they stay on when any provider has screens. On a computer without screens the tool gives the model a clear error · `src/Autobots.Agent/Tools/ScreenTools.cs`, `src/Autobots.Api/Screens/ScreenService.cs`

**Tradeoffs accepted**
- A switch of provider gives the bot a new, empty home folder. The old Docker volume or claim stays and is not copied.
- The image must be visible to the cluster. Docker Desktop Kubernetes sees local images; kind needs `kind load docker-image`.

**Out of scope**
- Screens (view, control, screen tools) on Kubernetes computers. The screen processes live in the supervisor, which reaches only Docker.
- Kubernetes network policies for egress.

## Issue #20 - Screens: see and control the bot's desktop
_Branch: cs-port-v2 · 2026-12-15_

**Decisions**
- **Transport:** x11vnc and websockify run inside the computer container, as in the TypeScript stack. The supervisor orchestrates: it starts the transports, writes the token files, and publishes the gateway port on the host loopback, so the web app (a host process in this stack) can reach it. One gateway per computer serves every screen; view and control are separate x11vnc processes on separate Unix sockets, and the websockify TokenFile plugin picks the socket by capability token · `src/Autobots.Supervisor/ScreenScripts.cs`, `src/Autobots.Supervisor/ComputerStore.cs`
- **Capability URL:** a sealed AES-GCM token in the path `/novnc/session/{view|control}/{expiresAt}.{token}`, keyed with SHA-256 of `SCREEN_PROXY_SECRET`, as the TypeScript stack does. The sealed payload holds the direct gateway URL (with the VNC token) and the scope (bot, computer, control lease). The browser never sees the VNC token · `src/Autobots.Api/Screens/ScreenCapability.cs`
- **Authority check:** the web proxy asks the api (`POST /api/internal/screen-target`, bearer secret) before it forwards a page or a WebSocket. The api checks the computer state and the control lease, and refuses fail closed. The proxy maps `/websockify` to the nested target path, so the VNC token stays server-side · `src/Autobots.Web/Screens/`, `src/Autobots.Api/Screens/ScreenEndpoints.cs`
- **Web gateway:** YARP `IHttpForwarder` (direct forwarding: a destination per request, WebSocket support), not a static route: every screen has its own target port · `src/Autobots.Web/Program.cs`
- **Control lease:** one holder per computer; the lease id is the control token; expiry with heartbeat renewal. Revocation happens at the gateway: the supervisor empties the token file and stops the control x11vnc, which ends live connections at once. A background job expires leases and revokes them · `src/Autobots.Data/Entities/Platform.cs`, `src/Autobots.Api/Screens/`, `src/Autobots.Supervisor/ScreenService.cs`
- **Model screen tools:** screenshot, click, type and scroll through a new optional provider contract `IScreenProvider`. A tool result can carry an image: the run stores it in the call block and the model reads it as a `DataContent` beside the text · `src/Autobots.Agent/Computers/IScreenProvider.cs`, `src/Autobots.Agent/Tools/ScreenTools.cs`, `src/Autobots.Agent/RunExecutor.Tools.cs`
- **Computer-use role:** when a computer-use model is set and it is not the main model, the main model gets `enter_computer_mode` instead of the screen tools. The call runs a nested loop on the computer-use model with the screen tools until it calls `leave_computer_mode(summary)` or reaches the round limit. Both model pins go in the checkpoint · `src/Autobots.Agent/RunExecutor.Tools.cs`, `src/Autobots.Agent/Tools/ComputerMode.ToolDefinition.cs`
- **PWA viewer:** a screen page on a bot shows the screen in an iframe with "Take control" and "Give back" buttons. The page asks the api for the view URL, then for a control lease; the web app proxies both through the capability route · `src/Autobots.Web/Controllers/`, `src/Autobots.Web/Views/`

**During implementation**
- **View keeps a running control:** the supervisor mode endpoint stops the control only when the request carries a control token. A view request without a token never touches a control that runs, so a second viewer does not end the first. This matches the TypeScript `setScreenControl`, where no token is a no-op · `src/Autobots.Supervisor/ScreenService.cs`
- **Reload keeps control:** the view-url endpoint returns the control URL when the caller holds a live lease, so a page reload stays in control instead of dropping to view · `src/Autobots.Api/Screens/ScreenService.cs`
- **Release order:** give back stops the control in the supervisor first, then removes the lease row. A failed stop leaves the lease for a retry instead of orphaning the control · `src/Autobots.Api/Screens/ScreenService.cs`
- **Secret roles:** the web app holds `SCREEN_PROXY_SECRET` only as the bearer of the api internal check; it never opens a capability. The api seals and opens every token · `src/Autobots.Web/Services/ScreenTargetApi.cs`, `src/Autobots.AppHost/AppHost.cs`
- **Lease expiry:** a worker background service expires leases past their time and revokes the control at the gateway, so a closed page ends its lease without a person giving it back · `src/Autobots.Agent/Computers/ScreenLeaseExpirer.cs`
- **Screen proxy:** the web app forwards each screen route with a YARP direct forward and a request transformer that rewrites the target URL the api resolved, so the browser path and the gateway path differ (the websockify socket carries the VNC token) · `src/Autobots.Web/Services/ScreenProxy.cs`

**Tradeoffs accepted**
- An open stream is checked at each handshake, not re-checked every second like the TypeScript stack. Gateway revocation ends the connection at release or expiry, so a revoked lease cannot keep a stream alive for long.
- The api does not re-resolve the target port at each authority check. The computer keeps its published port while it runs; a new computer gets a new capability URL.
- The nested computer-mode calls skip the approval flow. Only screen tools run there, and they act on the bot's own screen.
- The computer-use model is not checked for image vision. An assigned model is used as the settings name it.

**Out of scope**
- The terminal over the control lease, the page browser tools (`browser_navigate`, `browser_snapshot`, `browser_act`), waiting takeover, and screenshot attachments.
- The screen peer network modes of the TypeScript stack (isolated and internal networks). Computers publish one loopback port.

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
