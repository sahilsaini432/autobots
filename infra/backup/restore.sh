#!/bin/sh
# Restores a backup of backup.sh into a Docker Compose deploy of Autobots.
#
# Usage: infra/backup/restore.sh <folder with docker-compose.yaml> <autobots-<time>.dump> <data-<time>.tar.gz>
# Start the deploy once before the restore (docker compose up -d), so the database and the volume exist.
# The script stops web, api and worker, replaces the database and the files, and starts them again.
set -eu

deploy="${1:?Give the folder with docker-compose.yaml.}"
dump="${2:?Give the database dump.}"
data="${3:?Give the data archive.}"
dump="$(cd "$(dirname "$dump")" && pwd)/$(basename "$dump")"
data_dir="$(cd "$(dirname "$data")" && pwd)"
data_file="$(basename "$data")"
project="$(cd "$deploy" && docker compose config --format json | sed -n 's/^ *"name": *"\([^"]*\)".*/\1/p' | head -n 1)"

cd "$deploy"
docker compose stop web api worker
docker compose exec -T postgres sh -c \
  'PGPASSWORD="$POSTGRES_PASSWORD" pg_restore -h localhost -U postgres -d autobots --clean --if-exists --no-owner' \
  < "$dump"
docker run --rm -v "${project}_autobots-data:/data" -v "$data_dir:/backup:ro" alpine \
  sh -c "find /data -mindepth 1 -delete && tar -xzf '/backup/$data_file' -C /data"
docker compose start api worker web

echo "Restored $dump and $data."
