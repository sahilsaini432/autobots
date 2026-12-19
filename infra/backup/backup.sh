#!/bin/sh
# Backs up a Docker Compose deploy of Autobots: the Postgres database and the data volume (DATA_DIR).
#
# Usage: infra/backup/backup.sh <folder with docker-compose.yaml> [backup folder]
# The script writes autobots-<time>.dump and data-<time>.tar.gz. The services keep running; the dump is consistent,
# and a file written during the copy of the data volume is in the next backup.
set -eu

deploy="${1:?Give the folder with docker-compose.yaml.}"
out="${2:-./backups}"
stamp="$(date -u +%Y%m%dT%H%M%SZ)"
mkdir -p "$out"
out="$(cd "$out" && pwd)"
project="$(cd "$deploy" && docker compose config --format json | sed -n 's/^ *"name": *"\([^"]*\)".*/\1/p' | head -n 1)"

cd "$deploy"
docker compose exec -T postgres sh -c 'PGPASSWORD="$POSTGRES_PASSWORD" pg_dump -h localhost -U postgres -Fc autobots' \
  > "$out/autobots-$stamp.dump"
docker run --rm -v "${project}_autobots-data:/data:ro" -v "$out:/backup" alpine \
  tar -czf "/backup/data-$stamp.tar.gz" -C /data .

echo "Wrote $out/autobots-$stamp.dump and $out/data-$stamp.tar.gz"
