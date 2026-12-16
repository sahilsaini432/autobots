# Autobots

Autobots is an open source, self-hosted alternative to Grok Bot.
It is a fork of [Rakazo](https://github.com/elie222/rakazo).

Give each AI bot a job. Each one has its own memory, routines, apps, and computer. Run it on your
own machine, with the model you choose.

It is also an alternative to Meta Muse, OpenAI Dots, Instinct, OpenClaw, Hermes Agent, and Claude
Duet.

## Features

- Bots with their own instructions, model, memory and skills
- A computer for each bot (Docker or Kubernetes), with a screen you can watch and control
- Tools with approvals, MCP servers and connected apps
- Routines on a schedule
- Pages: reports and dashboards with charts and diagrams, shared by link
- Messaging apps
- Push notifications and offline reading in the installable web app
- An admin area for the install
- A CLI for the terminal

### Every bot gets a computer

A browser, terminal, files, and a full desktop. Watch it work, take control to sign in, and hand it back.

### Routines

Run a bot on a schedule and see every run.

### Pages

Bots build live dashboards and documents you can open full screen and share.

## Quick start

You need the .NET 10 SDK and Docker.

```sh
git clone <the address of this repository> autobots
cd autobots
dotnet run --project src/Autobots.AppHost
```

The Aspire dashboard opens with the address of the web app. Sign up; the first account is the admin. Add a model
connection in **Settings > Model connections**, then make a bot.

## Run on a server

[docs/self-host.md](./docs/self-host.md) shows three ways: the AppHost on one machine, Docker Compose, and Kubernetes
with a Helm chart. Each way includes the Aspire dashboard, and the guide has backup and restore steps.

## CLI

```sh
dotnet run --project src/Autobots.Cli -- login --server https://autobots.example.com --device
dotnet run --project src/Autobots.Cli -- chat Helper "hello"
```

See [docs/dotnet/cli.md](./docs/dotnet/cli.md).

## Development

```sh
dotnet build Autobots.slnx
dotnet format Autobots.slnx --verify-no-changes
dotnet test Autobots.slnx
```

The integration tests start Postgres with Testcontainers, so Docker must run. Read [AGENTS.md](./AGENTS.md) for the
rules of the code.

## Documentation

- [Self-hosting](./docs/self-host.md)
- [Computers](./docs/dotnet/computers.md)
- [Sandboxes in the dashboard](./docs/dotnet/aspire-sandboxes.md)
- [Agent runs](./docs/dotnet/agent-runs.md)
- [Tools and approvals](./docs/dotnet/tools-and-approvals.md)
- [MCP and integrations](./docs/dotnet/mcp-integrations.md)
- [Memory and skills](./docs/dotnet/memory-and-skills.md)
- [Routines](./docs/dotnet/routines.md)
- [Pages and file storage](./docs/dotnet/pages.md)
- [Messaging apps](./docs/dotnet/messaging.md)
- [Realtime updates](./docs/dotnet/realtime.md)
- [Push notifications and offline use](./docs/dotnet/push.md)
- [Admin area](./docs/dotnet/admin.md)
- [CLI](./docs/dotnet/cli.md)

## Thanks

- [Inbox Zero](https://getinboxzero.com/?utm_source=github&utm_medium=referral&utm_campaign=autobots_readme)
- [ConnectorMap](https://connectormap.luinbytes.dev/?utm_source=github&utm_medium=referral&utm_campaign=autobots_readme)
- [CodeRabbit](https://www.coderabbit.ai/?utm_source=github&utm_medium=referral&utm_campaign=autobots_readme)
- [Greptile](https://www.greptile.com/?utm_source=github&utm_medium=referral&utm_campaign=autobots_readme)
- [Snyk](https://snyk.io/?utm_source=github&utm_medium=referral&utm_campaign=autobots_readme)
- [Incredibuild](https://www.incredibuild.com/?utm_source=github&utm_medium=referral&utm_campaign=autobots_readme)
- [OpenSourceAlternatives.to](https://www.opensourcealternatives.to/?utm_source=github&utm_medium=referral&utm_campaign=autobots_readme)
- [Enclave](https://enclave.ai/?utm_source=github&utm_medium=referral&utm_campaign=autobots_readme)

## Stack

- .NET 10 and C#
- ASP.NET Core (minimal APIs, MVC, SignalR) and htmx
- PostgreSQL and Entity Framework Core
- Aspire for local runs, telemetry and deploys
- Docker and Kubernetes for computers

## Contributing

Contributions are welcome. Please read [CONTRIBUTING.md](./CONTRIBUTING.md) before opening a pull
request. For security vulnerabilities, follow [SECURITY.md](./SECURITY.md) instead of filing a public
issue.

Autobots is licensed under the [Apache License 2.0](./LICENSE).

Questions and ideas are welcome in the [Rakazo Discord community](https://discord.gg/RWwKa2Sn7h).
