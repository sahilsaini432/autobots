# Self-hosting Autobots

Autobots is a .NET 10 stack: a web app, an API, a worker, a migrator, a supervisor for Docker computers, and Postgres.
The Aspire AppHost in `src/Autobots.AppHost` describes the whole stack. Use it in one of two ways:

| Way | For | Computers |
| --- | --- | --- |
| [AppHost on one machine](#1-apphost-on-one-machine) | A home server or a test machine | Docker, with the sandbox view in the dashboard |
| [Docker Compose](#2-docker-compose) | One Linux server | Docker, through the supervisor |

Each way includes the Aspire dashboard for logs, traces and metrics.

## What you need

- A Linux machine with 4 CPUs, 8 GB of memory and 40 GB of disk, or more for many computers.
- Docker Engine 24 or later.
- The .NET 10 SDK, to build the services: <https://dot.net>.
- The Aspire CLI, for `aspire publish`: <https://aspire.dev>.
- A domain name that points at the server, for HTTPS.

Get the code:

```sh
git clone <the address of this repository> autobots
cd autobots
```

## 1. AppHost on one machine

The AppHost starts every service as a process on the machine, Postgres in a container, and the computers in Docker.

```sh
dotnet run --project src/Autobots.AppHost
```

The output shows the address of the dashboard and its sign-in link. The dashboard lists every service, the web app
address and the **Sandboxes** view of the computers.

- Postgres keeps its data in a Docker volume. The files of the services (attachments, page pictures) are in
  `src/Autobots.AppHost/.data`.
- The computers use the published computer image. To use a local build, run
  `docker build -t autobots-computer:latest infra/sandboxes/computer`. Then set the environment variable
  `Parameters__computer-image=autobots-computer:latest` for the AppHost.
- The variable can have more than one image, with commas between them. The first is the default, and the page that
  creates a bot shows the names. For bots that only search the web and keep files, build the smaller image with
  `docker build -f infra/sandboxes/computer-basic/Dockerfile -t autobots-computer-basic:latest infra/sandboxes/computer`,
  and set the variable to `autobots-computer:latest,autobots-computer-basic:latest`.
- To use another Postgres, set `ConnectionStrings:autobots` (for example in user secrets of the AppHost).
- This way binds the services to `localhost`. Put a reverse proxy in front of the web app for other machines.

## 2. Docker Compose

### Build the images

```sh
infra/deploy/build-images.sh
```

The script builds `autobots-api`, `autobots-worker`, `autobots-web`, `autobots-supervisor`, `autobots-migrator`,
`autobots-computer` and `autobots-computer-basic`, all with the tag `latest`.

The supervisor pulls the computer image `ghcr.io/sahilsaini432/dev-box:latest` when Docker does not have it.
To use the images that the script builds, set
`COMPUTER_IMAGE=autobots-computer:latest,autobots-computer-basic:latest`. To get a newer published image,
run `docker pull ghcr.io/sahilsaini432/dev-box:latest`.

### Write the compose file

```sh
cd src/Autobots.AppHost
aspire publish -o ../../deploy
cd ../..
```

`deploy/` now has `docker-compose.yaml` and `.env`. Fill in `.env`:

```sh
POSTGRES_PASSWORD=<openssl rand -hex 24>
SUPERVISOR_TOKEN=<openssl rand -hex 32>
SCREEN_PROXY_SECRET=<openssl rand -hex 32>
PUBLIC_HOST=autobots.example.com
COMPUTER_IMAGE=ghcr.io/sahilsaini432/dev-box:latest,ghcr.io/sahilsaini432/basic-box:latest
API_IMAGE=autobots-api:latest
WORKER_IMAGE=autobots-worker:latest
WEB_IMAGE=autobots-web:latest
SUPERVISOR_IMAGE=autobots-supervisor:latest
MIGRATOR_IMAGE=autobots-migrator:latest
```

Keep `.env` private. It holds the secrets of the deploy.

### Start

```sh
cd deploy
docker compose up -d
```

The migrator runs first and stops. Then the API, the worker and the web app start.

- The web app listens on `127.0.0.1:8080`. Put a reverse proxy with HTTPS in front of it. A Caddy example:

  ```text
  autobots.example.com {
      reverse_proxy 127.0.0.1:8080
  }
  ```

- The dashboard listens on `127.0.0.1:18888`. Open it through an SSH tunnel:
  `ssh -L 18888:127.0.0.1:18888 <server>`. The sign-in link is in `docker compose logs compose-dashboard`.
- The supervisor has the Docker socket of the host, so it can run the computers. It runs as root, because the socket
  gives root access already. The computers join the compose network, and the web app reaches their screens there.

### Upgrade

```sh
git pull
infra/deploy/build-images.sh
cd deploy
docker compose up -d
```

The migrator applies new migrations before the other services start. A migration always works with the previous
release, so a short overlap is safe.

## Backup and restore

### Docker Compose

```sh
infra/backup/backup.sh deploy /var/backups/autobots
```

The script writes a database dump (`autobots-<time>.dump`) and an archive of the data volume
(`data-<time>.tar.gz`). Run it from cron, and copy the files to another machine.

To restore, on the same server or on a new one:

1. Make the deploy as in [Docker Compose](#2-docker-compose), with the same `.env`.
2. Start it once with `docker compose up -d`, so the database and the volume exist.
3. Run the restore:

   ```sh
   infra/backup/restore.sh deploy /var/backups/autobots/autobots-<time>.dump /var/backups/autobots/data-<time>.tar.gz
   ```

The script stops the web app, the API and the worker, replaces the database and the files, and starts them again.
Computers are not in the backup: a bot gets a new computer when it needs one.

## After the first start

- The first account that signs up becomes the admin of the install. The admin area is at `/admin`.
- Add a model connection in **Settings > Model connections**.
- To use the CLI, see [CLI](./cli.md).

## Public extension search

- `Mcp:RegistryUrl` is the address of the MCP Registry. Empty turns registry search off. The default is
  `https://registry.modelcontextprotocol.io`.
- `Skills:PublicSearch` turns public skill search on or off. `false` turns it off. The default is `true`.
- Only the search text goes to these services.

## More

- [Computers](./computers.md)
- [Sandboxes in the dashboard](./aspire-sandboxes.md)
- [Pages and file storage](./pages.md)
- [Push notifications and offline use](./push.md)
- [Admin area](./admin.md)
