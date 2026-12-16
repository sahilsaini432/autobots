# Self-hosting Autobots

Autobots is a .NET 10 stack: a web app, an API, a worker, a migrator, a supervisor for Docker computers, and Postgres.
The Aspire AppHost in `src/Autobots.AppHost` describes the whole stack. Use it in one of three ways:

| Way | For | Computers |
| --- | --- | --- |
| [AppHost on one machine](#1-apphost-on-one-machine) | A home server or a test machine | Docker, with the sandbox view in the dashboard |
| [Docker Compose](#2-docker-compose) | One Linux server | Docker, through the supervisor |
| [Kubernetes](#3-kubernetes) | A cluster | Pods |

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
- To use another Postgres, set `ConnectionStrings:autobots` (for example in user secrets of the AppHost).
- This way binds the services to `localhost`. Put a reverse proxy in front of the web app for other machines.

## 2. Docker Compose

### Build the images

```sh
infra/deploy/build-images.sh
```

The script builds `autobots-api`, `autobots-worker`, `autobots-web`, `autobots-supervisor`, `autobots-migrator` and
`autobots-computer`, all with the tag `latest`.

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
COMPUTER_IMAGE=autobots-computer:latest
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

## 3. Kubernetes

### Build and push the images

```sh
infra/deploy/build-images.sh registry.example.com/autobots 1.0
docker push registry.example.com/autobots/api:1.0   # and worker, web, migrator, computer
```

The cluster does not use the supervisor image.

### Write the Helm chart

```sh
cd src/Autobots.AppHost
Deploy__Target=kubernetes aspire publish -o ../../chart
cd ../..
```

The publish asks for the parameter values (`postgres-password`, `screen-proxy-secret`, `public-host`). The chart does
not keep them, so any value is good here; the values file below gives the real ones. To skip the questions, give them with
`env`, for example `env Parameters__postgres-password=unused Deploy__Target=kubernetes aspire publish -o ../../chart`.

Make a values file, for example `autobots-values.yaml`, and keep it private:

```yaml
parameters:
  migrator: { migrator_image: registry.example.com/autobots/migrator:1.0 }
  api: { api_image: registry.example.com/autobots/api:1.0 }
  worker: { worker_image: registry.example.com/autobots/worker:1.0 }
  web: { web_image: registry.example.com/autobots/web:1.0 }
secrets:
  postgres: { postgres_password: <password> }
  migrator: { postgres_password: <password> }
  api: { postgres_password: <password>, screen_proxy_secret: <secret> }
  worker: { postgres_password: <password> }
  web: { screen_proxy_secret: <secret> }
config:
  api: { computer_image: registry.example.com/autobots/computer:1.0, public_host: autobots.example.com }
  worker: { computer_image: registry.example.com/autobots/computer:1.0, public_host: autobots.example.com }
```

### Install

```sh
helm upgrade --install autobots ./chart -n autobots --create-namespace -f autobots-values.yaml
```

- The data volume `autobots-data` needs a storage class with `ReadWriteMany` (for example NFS or a cloud file share),
  because the API and the worker can run on different nodes.
- The chart has a service account, a role and a role binding, `autobots-computers`. They let the API and the worker
  make computer pods and their volumes in the namespace of the release.
- The web service is `ClusterIP`. Give it an ingress with HTTPS for `autobots.example.com`, port 8080.
- Open the dashboard with `kubectl -n autobots port-forward svc/kubernetes-dashboard-service 18888`.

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

### Kubernetes

```sh
kubectl -n autobots exec statefulset/postgres-statefulset -- \
  sh -c 'PGPASSWORD="$POSTGRES_PASSWORD" pg_dump -h localhost -U postgres -Fc autobots' > autobots.dump
```

Back up the `autobots-data` volume with the snapshot tool of your storage. To restore, scale `web`, `api` and `worker`
to zero, run `pg_restore --clean --if-exists --no-owner` in the Postgres pod with the dump on standard input, restore
the volume, and scale them up again.

## After the first start

- The first account that signs up becomes the admin of the install. The admin area is at `/admin`.
- Add a model connection in **Settings > Model connections**.
- To use the CLI, see [CLI](./cli.md).

## More

- [Computers](./computers.md)
- [Sandboxes in the dashboard](./aspire-sandboxes.md)
- [Pages and file storage](./pages.md)
- [Push notifications and offline use](./push.md)
- [Admin area](./admin.md)
