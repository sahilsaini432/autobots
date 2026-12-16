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

## Supervisor

The computers do not live in the api or the worker. A separate supervisor service owns the Docker socket and makes the
containers. It listens on a local address and port (default `127.0.0.1:7091`) and every request carries a bearer token.
The api and the worker reach it with `SupervisorSandboxProvider`, an HTTP client. `ISandboxProvider` is the port of
`packages/adapter-kit/src/interfaces.ts`. It has four calls: `EnsureRunningAsync`, `ExecAsync`, `StopAsync` and
`DeleteAsync`. File operations are commands (`SandboxFiles`), so a new provider only needs `ExecAsync`.

The supervisor makes each computer from the computer image in `infra/sandboxes/computer`. The AppHost builds that image
and gives the reference it built to the supervisor as `Sandbox:Image`.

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

- The container name is `sandbox-<bot-slug>-<id>`, or `sandbox-team-<id>`. The name is stable, so a second call finds the same computer.
- Labels: `autobots.sandbox`, `autobots.bot-id` (private computers), `autobots.space-id`, `autobots.provider`, `autobots.computer-id`, `autobots.scope`.
- The home folder is the volume `autobots-ws-<computer id>`, mounted at `/home/autobots`, the home of the image. A deleted container keeps its home folder.
- Limits: 1 GiB memory, 1 CPU and 512 processes. A command runs as the computer's own user, and the container has no mount of the host.
- The supervisor reaches Docker with the default settings of `Docker.DotNet`. It needs access to the Docker socket.
- A command that the timeout stops can leave a child process in the container. The container limits stay in force.
## Kubernetes computers

A computer can also run as a pod in a Kubernetes cluster. The api and the worker talk to the cluster through
`KubernetesSandboxProvider` (`src/Autobots.Agent/Computers/Kubernetes`). No supervisor is necessary.

- Each computer is one pod with the computer name and the same labels as a container.
- The home folder is the persistent volume claim `<name>-workspace`, mounted at `/home/autobots`.
- A stop or a delete removes the pod. The claim stays, so the next tool call makes the pod again with the same files.
- Commands and files use the exec API of the cluster. The pod declares the screen gateway port `6080` with the name `screen`.
- Screens (screen tools, view and control) are available only on Docker computers.

Settings, in the `Sandbox:Kubernetes` section:

| Setting | Default | Notes |
| --- | --- | --- |
| `Enabled` | `false` | Turns the provider on. `Sandbox:Provider=kubernetes` also turns it on and makes it the default. |
| `Namespace` | `default` | The namespace of the pods and claims. |
| `Image` | `debian:bookworm-slim` | The AppHost gives the computer image it built. The cluster must see it. |
| `StorageSize` | `5Gi` | The size of each workspace claim. |
| `StorageClass` | (cluster default) | The storage class of each workspace claim. |

In a pod the provider uses the service account of the pod. On a host it uses the kubeconfig file.

### Local use

1. Turn on Kubernetes in Docker Desktop. Docker Desktop Kubernetes sees the local images. With kind, load the image
   with `kind load docker-image <image>`.
2. Start the AppHost with `Sandbox__Kubernetes__Enabled=true`. The AppHost then gives the api and the worker the
   Kubernetes settings, and the dashboard shows the computer pods under `sandboxes` with their pod logs.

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

In a Kubernetes deploy, an empty `Sandbox:Kubernetes:Namespace` means the namespace of the pod.

## Egress

`Sandbox:Egress` (or `SANDBOX_COMPUTER_EGRESS`) is `open` (the default), `restricted` or `auto`. With `restricted` or
`auto`, the supervisor starts a probe container at startup that tries to reach `https://example.com`. If the probe gets
through, `restricted` refuses new computers and `auto` logs a warning and keeps open egress. The host firewall rules
are the job of the operator; this repository has no script for them.
