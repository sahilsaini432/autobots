# Sandbox containers in the Aspire dashboard

Result of the spike: **dynamic resources work.** A container made at run time shows in the
dashboard Resources tab, with its state, properties and console log.

## How it works

- `sandboxes` is a custom parent resource in the AppHost (`AddSandboxes`).
- `SandboxResourceWatcher` is a hosted service in the AppHost. It lists containers with the label
  `autobots.sandbox=true`, then follows Docker events for that label (`Docker.DotNet`).
- For each container it makes a `SandboxResource` object that is **not** in the app model, and publishes
  it with `ResourceNotificationService.PublishUpdateAsync`. A `Parent` relationship points to `sandboxes`.
- State: `Running`, `Starting` (created or restarting) or `Exited` (with the exit code).
- Properties: container id, image and every label that starts with `autobots.` (as `provider`, `bot-id`, `space-id`, `computer-id`, `scope`).
- Console log: `Containers.GetContainerLogsAsync` streams into `ResourceLoggerService`.
- A removed container is hidden (`IsHidden`).

## How to check

1. Run `aspire run`.
2. `docker run -d --label autobots.sandbox=true --name sb-test alpine sh -c "while true; do date; sleep 2; done"`
3. `sb-test` shows under `sandboxes` as Running. Its log shows the dates.
4. `docker stop sb-test`. The state changes to Exited.

Checked in a scratch AppHost that holds only the sandbox code: the resource update stream showed
`Running` with the parent link, log lines every two seconds, then `Exited` with code 137.

## Limits

- The dashboard shows what the AppHost publishes. Resource state lives in the AppHost process: after
  an AppHost restart the watcher lists the containers again, so nothing is lost.
- Dynamic resources have no dashboard commands (start, stop) and no health checks. Use them for view only.
- Telemetry: see "Telemetry" below.
- If Docker is not reachable the watcher logs a warning and stops. The rest of the stack runs.
- The Kubernetes computer will need its own watcher. The resource shape stays the same.

## Telemetry

The AppHost reads the OTLP endpoint of the dashboard (`ASPIRE_DASHBOARD_OTLP_HTTP_ENDPOINT_URL` or `DOTNET_DASHBOARD_OTLP_ENDPOINT_URL`).
It gives the `supervisor`, the `api` and the `worker` these settings (`SandboxTelemetry`):

- `SANDBOX_OTLP_ENDPOINT`: the endpoint as a container sees it (`localhost` becomes `host.docker.internal`).
- `SANDBOX_OTLP_PROTOCOL` and `SANDBOX_OTLP_HEADERS` (the API key of the dashboard).

The supervisor puts them into each computer as `OTEL_EXPORTER_OTLP_ENDPOINT`, `OTEL_EXPORTER_OTLP_PROTOCOL` and `OTEL_EXPORTER_OTLP_HEADERS`.
It also sets `OTEL_SERVICE_NAME` to the container name. The dashboard shows telemetry on the resource with the same name.

- Logs: the console log of the container, as before.
- Metrics: a plain container has no program that reports CPU and memory. `SandboxMetrics` in the AppHost reads the Docker stats of each
  running container and sends `container.cpu.utilization` and `container.memory.usage` with the service name of the container.
- Traces: the `run` span (the run) and the tool spans (`sandbox.shell`, ...) are in the trace of the api request that started the run.
  The shell tool passes the `TRACEPARENT` of its span to the command. A program in the container that reads `TRACEPARENT`
  joins the same trace. The supervisor makes a `computer.exec` span for each command. It continues the trace of the api call,
  because the HTTP client of the provider carries the traceparent.

The dashboard needs an OTLP endpoint that a container can reach. A container does not trust the development certificate of an
`https` endpoint, so use the `http` endpoint of the dashboard (`ASPIRE_ALLOW_UNSECURED_TRANSPORT`).
