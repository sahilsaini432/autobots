# MCP integrations

A bot can use the tools of MCP servers. A server is an *integration* of a space. An admin adds it and attaches it to bots.
The code is in `src/Autobots.Agent/Integrations`, `src/Autobots.Api/Integrations` and the `/integrations` page of `Autobots.Web`.

## Model

- `integrations`: name, transport (`http` or `stdio`) and address. The secret part is one encrypted text (`SecretProtector`):
  headers, command, arguments, environment and OAuth state. No API call returns a secret value.
- `bot_integrations`: the integrations that a bot uses.
- The catalog (`IntegrationCatalog`) lists servers that a person can add with one click.

## Tools in a run

- `McpToolSource` gives the tools of the integrations of a bot. `ToolRegistry.ForBotAsync` joins them with the built-in tools for each attempt.
- The model sees `<integration>__<tool>` (letters, digits, `_` and `-`, at most 64 characters).
- `McpConnections` keeps one connection for each integration and closes it after 10 minutes of no use. A change of the integration opens a new one.
- A server that is down gives no tools, and the run continues. `isError` in a result becomes a call with status `error`.
- The tools show in the bot settings, so a person can set "ask first" for each one.

## OAuth

1. A test of a server that answers 401 starts the flow of the MCP SDK. The API answers `needs-auth` with the address of the OAuth server.
2. The web page sends the browser to that address. The OAuth server sends the person back to
   `<Mcp:OAuthRedirectBase>/integrations/<id>/oauth/callback?code=...`.
3. The web app posts the code to `/api/spaces/{id}/integrations/{integrationId}/oauth`. The waiting connection ends its flow.
4. The OAuth client (dynamic registration) and the tokens are saved in the encrypted config. A restart keeps them.

A run never waits for a person. Before the access is allowed, the bot has no tools of that server.
The waiting connection lives in the memory of the api process, so the test and the callback must reach the same api instance.

## Local servers

A stdio server is a program that the host starts. It runs with the rights of the process, but it does not get the environment variables of the process.
It is off until the host sets `Mcp:AllowStdio` to `true`. The AppHost sets it, because it is a local stack. Do not set it on a host that serves people you do not trust.

## Settings

| Setting | Meaning |
| --- | --- |
| `Mcp:AllowStdio` | Allows local programs. The default is `false`. |
| `Mcp:OAuthRedirectBase` | The public address of the web app. Empty turns OAuth off. |

## How to check

1. Open `/integrations`. Add "Everything (test server)". It needs `npx` on the host.
2. Press Test. The page lists the tools, for example `echo`.
3. Save the bot under the integration. Ask the bot to call its `echo` tool. The chat shows the call and the result.
