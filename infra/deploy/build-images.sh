#!/bin/sh
# Builds the container images of Autobots with the .NET SDK and the computer images with Docker.
#
# Usage: infra/deploy/build-images.sh [registry/prefix] [tag]
#   infra/deploy/build-images.sh                       -> autobots-api:latest, autobots-computer:latest, ...
#   infra/deploy/build-images.sh registry.example.com/autobots 1.0
#                                                      -> registry.example.com/autobots/api:1.0, ...
# Run it from the root of the repository.
set -eu

prefix="${1:-}"
tag="${2:-latest}"

name() {
  if [ -n "$prefix" ]; then echo "$prefix/$1"; else echo "autobots-$1"; fi
}

for project in api worker web supervisor migrator; do
  case "$project" in
    migrator) path="src/Autobots.Data.Migrator/Autobots.Data.Migrator.csproj" ;;
    api) path="src/Autobots.Api/Autobots.Api.csproj" ;;
    worker) path="src/Autobots.Worker/Autobots.Worker.csproj" ;;
    web) path="src/Autobots.Web/Autobots.Web.csproj" ;;
    supervisor) path="src/Autobots.Supervisor/Autobots.Supervisor.csproj" ;;
  esac
  dotnet publish "$path" -c Release -t:PublishContainer \
    -p:EnableSdkContainerSupport=true \
    -p:ContainerRepository="$(name "$project")" \
    -p:ContainerImageTag="$tag"
done

docker build -t "$(name computer):$tag" infra/sandboxes/computer
docker build -f infra/sandboxes/computer-basic/Dockerfile -t "$(name computer-basic):$tag" infra/sandboxes/computer

echo "Built the images with the tag $tag:"
for image in api worker web supervisor migrator computer computer-basic; do
  echo "  $(name "$image"):$tag"
done
