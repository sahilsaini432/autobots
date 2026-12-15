# Docker computer

A bot can have a computer. It is a Linux container with a workspace folder. The bot uses it through four tools.
The code is in `src/Autobots.Agent` (`Computers/`, `Tools/ComputerTools.cs`).

## Tools

| Tool | Notes |
| --- | --- |
| `shell` | Runs `sh -c <command>`. The default limit is 30 seconds. The most is 55 seconds. Long output keeps its start and its end. |
| `read_file` | Reads a text file. It returns the first 100,000 bytes. |
| `write_file` | Writes a text file of 256,000 bytes or less. It makes the folders and replaces the file. |
| `list_files` | Lists one folder. Folders come first. |

A relative path starts in `/workspace`. The tools are off until the host sets `Sandbox:Provider` to `docker`.
The AppHost sets it for `api` and `worker`.

## Provider

`ISandboxProvider` is the port of `packages/adapter-kit/src/interfaces.ts`. It has four calls:
`EnsureRunningAsync`, `ExecAsync`, `StopAsync` and `DeleteAsync`.
File operations are commands (`SandboxFiles`), so a new provider only needs `ExecAsync`.
A command gets no input stream. A Windows named pipe cannot close one side of a Docker exec stream, so the text of a file goes in base64 arguments.

`DockerSandboxProvider` uses `Docker.DotNet`:

- The container name is `sandbox-<bot-slug>-<computer id>`, or `sandbox-team-<computer id>`. The name is stable, so a second call finds the same computer.
- Labels: `autobots.sandbox`, `autobots.bot-id` (private computers), `autobots.space-id`, `autobots.provider`, `autobots.computer-id`, `autobots.scope`.
- Limits: 1 GiB memory, 1 CPU and 512 processes. The image is `debian:bookworm-slim`. Set `Sandbox:Image` to change it.
- The workspace is the volume `autobots-ws-<computer id>`. A deleted container keeps its workspace.

## Computers of a bot

- A bot without `ComputerId` gets a private computer at its first tool call. Two calls at the same time make one computer.
- A team computer is a `computers` row with scope `team`. Many bots can point to it with `ComputerId`.
- Each tool call starts the computer when it is stopped, and sets `last_used_at`.
- `ComputerIdleStopper` runs in the worker. It stops a computer that no tool used for 15 minutes. The workspace stays.

## Limits

- The Docker provider reaches Docker with the default settings of `Docker.DotNet`. The api and the worker need access to the Docker socket.
- A command that the timeout stops can leave a child process in the container. The container limits stay in force.
- The shell tool runs as root in the container. The container has no mount of the host.
