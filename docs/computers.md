# Docker computer

A bot can have a computer. It is a Linux container with a home folder that holds its files. The bot uses it through
shell and file tools, and through screen tools when it has a screen.
The tools are in `src/Autobots.Agent` (`Computers/`, `Tools/`). The container lifecycle is in `src/Autobots.Supervisor`.

## Tools

| Tool | Notes |
| --- | --- |
| `shell` | Runs `sh -c <command>`. The default limit is 30 seconds. The most is 55 seconds. Long output keeps its start and its end. |
| `read_file` | Reads a text file. It returns the first 100,000 bytes. |
| `write_file` | Writes a text file of 256,000 bytes or less. It makes the folders and replaces the file. |
| `list_files` | Lists one folder. Folders come first. |
| `screenshot` | Takes a screenshot of the screen of the bot. The image goes back to the model with the result. The screen starts when it is not running. |
| `click` | Clicks at a point on the screen. |
| `type` | Types text into the focused window. |
| `scroll` | Scrolls the screen. |
| `enter_computer_mode` | Hands the screen work to a computer-use model. The main model gets it when a computer-use model is set and it is not the main model. |

A relative path starts in the bot's home folder. The tools are off until the host sets `Sandbox:Provider` to `docker`
and `Sandbox:SupervisorUrl` to the address of the supervisor. The AppHost sets both for `api` and `worker`.

## When it starts

A new bot with a computer gets its computer at once, in the background. The first start downloads the image, which can
take some minutes. An idle computer stops, and the next tool call or start makes it run again.

The supervisor refreshes the configured images in the background on startup. If the registry is unavailable, it keeps
using the local image. A running computer keeps its image until it stops; on its next start, an outdated container is
recreated using the local image. Its home volume stays, but changes outside the home folder and running processes do
not. Images published after supervisor startup are picked up after the next startup.

## Supervisor

The computers do not live in the api or the worker. A separate supervisor service owns the Docker socket and makes the
containers. It listens on a local address and port (default `127.0.0.1:7091`) and every request carries a bearer token.
The api and the worker reach it with `SupervisorSandboxProvider`, an HTTP client. `ISandboxProvider` is the port of
`packages/adapter-kit/src/interfaces.ts`. It has four calls: `EnsureRunningAsync`, `ExecAsync`, `StopAsync` and
`DeleteAsync`. File operations are commands (`SandboxFiles`), so a new provider only needs `ExecAsync`.

The supervisor makes each computer from one of the configured images. The AppHost passes the parameter `computer-image`
to the supervisor and the api as `Sandbox:Image`: one or more image references with commas between them.

## Image of a bot

The page that creates a bot shows a list of the images when `Sandbox:Image` has more than one. The name in the list is
the last part of the reference without its tag, so `ghcr.io/example/computer-basic:latest` shows as `computer-basic`.
The first image is the default. A bot that chose no image uses it.

- A bot keeps its image (`bots.computer_image`). To use another image, delete the bot and create it again.
- A bot gets a new tag of its image: when the settings have one image of the same repository, the computer uses that one.
- When an image is renamed, new bots see the new name. The bots of the old image continue to use the old reference, so
  keep it in the registry or on the host while such bots exist.

## Programs

There are two images:

| Image | Dockerfile | Contents |
| --- | --- | --- |
| `computer` | `infra/sandboxes/computer` | The desktop, the browser, the file tools, the developer tools and the coding CLIs. |
| `computer-basic` | `infra/sandboxes/computer-basic` | The desktop, the browser and the file tools. It is for bots that search the web and keep files. |

The file tools read text, PDF files and spreadsheets (`rg`, `fd`, `jq`, `pdftotext`, `openpyxl`). The `computer-basic`
image has no Git, Docker, .NET SDK, `npx`, `uvx` or coding CLI, so an MCP server that starts with `npx` or `uvx` needs the
`computer` image.

The `computer` image has Claude Code, the GitHub Copilot CLI, OpenCode, Node.js with `npx`, uv with `uvx` and the
.NET 10 SDK. The Dockerfile pins each version and checks its hash. Their self-update is off, so change the version in
the Dockerfile to update one. `npm install -g` and `uv tool install` write to `~/.local`, which stays
when the computer is made again. `dotnet tool install -g` writes to `~/.dotnet/tools`, which also stays.

## Skills and MCP servers on the computer

The database holds the wanted state: the skills and the MCP servers that the bots of the computer attach.
`ComputerSetup` (`src/Autobots.Agent/Computers/ComputerSetup.cs`) makes a hash of the wanted skill and server
list, a SHA256 of the setup version, the sorted `id:slug` lines and the server lines, and it compares the hash
with `computers.setup_hash`. The server writes the skill files; the model takes no part.

The setup runs when the computer opens, at its first tool call. It also runs at once after a person attaches,
detaches or installs a skill or a server while the computer runs. A stopped computer gets its setup at its next start.

The setup runs the embedded program `computer-setup.py` as a command: `python3 -I -c <script text> <command>`. A
command goes through `ISandboxProvider`, so every provider works, and old images work.

| Folder | Role |
| --- | --- |
| `~/.agents/skills/<slug>` | The real folder of each skill. The GitHub Copilot CLI and OpenCode read it. |
| `~/.claude/skills/<slug>` | A symbolic link to the real folder. Claude Code reads it. |

The manifest `~/.autobots/setup.json` lists the skills and the servers that the script wrote, and a lock file
`~/.autobots/setup.lock` keeps two setup runs apart. The script changes and removes only manifest items. A folder
or a link that a person or a bot made is a conflict: the script keeps it and logs the slug.

A setup failure does not stop the tool call. `ComputerSetup.ApplyAsync` logs the failure and keeps the old hash,
so the next use tries again.

`ComputerServers` (`src/Autobots.Agent/Computers/ComputerServers.cs`) reads the `http` and `computer`
integrations of the bots of the computer. The setup writes one entry of each server into the config of each CLI.
The `stdio` transport stays a program of the host.

| CLI | Config file | Variable form |
| --- | --- | --- |
| Claude Code | `~/.claude.json`, `mcpServers` | `"${VAR:-}"` |
| GitHub Copilot CLI | `~/.copilot/mcp-config.json`, `mcpServers` | `"${VAR}"` |
| OpenCode | `~/.config/opencode/opencode.json`, `mcp.servers` | `"{env:VAR}"` |

The config holds the variable names, not the values. Each variable has the form `AUTOBOTS_MCP_<SERVER>_<KEY>`:
the slug of the server and the name of its header or env entry. The `shell` tool gives these variables to the
command, and only to the bot that has the server. A bot secret with the same name wins. The output hides the
values.

Before the setup, the system refreshes an OAuth token that expires in less than 60 seconds and has a refresh
token. A server that waits for a sign-in has no token, so the setup leaves it out.

A name that a person uses already on the computer stays out: the script reports a conflict, and the name goes
into `computers.taken_names` as `server:<slug>` or `skill:<slug>`. A new slug avoids the taken names, and a
repeat gets a number, for example `helper-2`.

After a change of the OpenCode config, the script stops the OpenCode service with `opencode service stop`. It
does this only when one service process runs alone. It ignores all failures.

Limits: the terminal panel of a bot sees the skills and the server config files, but it does not get the server
variables; only the `shell` tool does. The command, the args and the address of a server are plain text in the
config, so a token must go into a header or an environment variable, not into an argument or a URL.

Tests: `test_computer_setup.py` tests the script in a temporary home folder. Run it from the repo root on each
system with Docker. On Windows, use Git Bash, because `fcntl` does not work there:

```
tar -cf - -C src/Autobots.Agent/Computers computer-setup.py test_computer_setup.py | docker run --rm -i -e LD_PRELOAD= --entrypoint sh <computer image> -c 'mkdir /tmp/t && cd /tmp/t && tar -xf - && python3 test_computer_setup.py'
```

`test_mcp_bridge.py` tests the bridge with a fake server. It needs Docker on Windows, because `fcntl` and `fork`
do not work there. Run it the same way:

```
tar -cf - -C src/Autobots.Agent/Computers mcp-bridge.py test_mcp_bridge.py | docker run --rm -i -e LD_PRELOAD= --entrypoint sh <computer image> -c 'mkdir /tmp/t && cd /tmp/t && tar -xf - && python3 test_mcp_bridge.py'
```

## Screens

A bot can have a screen on its computer: one X display, one window manager and one browser profile. The screen starts
at the first screen tool call or viewer request, and it closes after 30 minutes without use. A screen that a person
controls stays open. The screen tools act on the screen of the bot through `IScreenProvider`, which
`SupervisorSandboxProvider` implements with HTTP calls to the supervisor.

A tool result can carry an image. The run stores the image in the call block of the message, and the model reads it as
image content beside the text of the result.

## View and control from the PWA

A person can see and drive the screen of a bot from the web app. The screen page on a bot (`/bots/{id}/screen`) shows
the screen in an iframe. "Take control" asks for a control lease; "Give back" ends it. One account holds a computer at
a time. The page renews its lease while it is open, and a worker ends leases that expire.

The stream runs through x11vnc and websockify inside the container. The supervisor starts the transports, writes the
gateway token files, and publishes the gateway port on the host loopback. The web app proxies the screen routes to
that port. Each route path carries a sealed capability token (`/novnc/session/{view|control}/{expiresAt}.{token}`),
keyed with `SCREEN_PROXY_SECRET`. The api opens the token, checks the computer and the lease, and maps the path to the
gateway URL. The web app forwards the page and the WebSocket, and the browser never sees the VNC token. The
`src/Autobots.Api/Screens` and `src/Autobots.Web/Services/ScreenProxy.cs` code holds this path.

## Computers of a bot

- A bot without `ComputerId` gets a private computer at its first tool call. Two calls at the same time make one computer.
- A team computer is a `computers` row with scope `team`. Many bots can point to it with `ComputerId`.
- Each tool call starts the computer when it is stopped, and sets `last_used_at`.
- `ComputerIdleStopper` runs in the worker. It stops a computer that no tool used for 15 minutes. The home folder stays.

## Home folder and limits

- The container name is `autobots-<bot-slug>`, or `autobots-team`. A name that another computer already uses gets a number, for example `autobots-helper-2`. The name is saved in `computers.external_id` before the container starts, and it stays the same, so a second call finds the same computer.
- Labels: `autobots.sandbox`, `autobots.bot-id` (private computers), `autobots.space-id`, `autobots.provider`, `autobots.computer-id`, `autobots.scope`.
- The home folder is the volume `autobots-ws-<computer id>`, mounted at `/home/autobots`, the home of the image. A deleted container keeps its home folder.
- Limits: 1 GiB memory, 1 CPU and 512 processes. A command runs as the computer's own user, and the container has no mount of the host.
- The supervisor reaches Docker with the default settings of `Docker.DotNet`. It needs access to the Docker socket.
- A command that the timeout stops can leave a child process in the container. The container limits stay in force.

## Provider of a space

When the server offers more than one provider, a space admin picks the provider of new computers on the settings
page (`PUT /api/spaces/{id}/computers/settings`). A space without a choice uses `Sandbox:Provider`. A private computer
of another provider is deleted and made again with the new provider at the next tool call, so its files do not move.
A team computer keeps its provider.

A space admin can delete the computer of a bot on the bot settings page (`DELETE /api/spaces/{id}/bots/{botId}/computer`).
The files stay, and the next tool call makes a new computer.

## Computers in a container deploy

When the supervisor runs in a container (the Docker Compose deploy), set `Sandbox:Network` to the Docker network of
the other services. The computers then join that network, Docker publishes no port, and the screen address is
`http://<computer name>:<gateway port>`. Without the setting, Docker publishes the screen port on the host loopback,
which only host processes reach.

## Egress

`Sandbox:Egress` (or `SANDBOX_COMPUTER_EGRESS`) is `open` (the default), `restricted` or `auto`. With `restricted` or
`auto`, the supervisor starts a probe container at startup that tries to reach `https://example.com`. If the probe gets
through, `restricted` refuses new computers and `auto` logs a warning and keeps open egress. The host firewall rules
are the job of the operator; this repository has no script for them.
