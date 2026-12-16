# CLI

`src/Autobots.Cli` is the `autobots` command. It talks to the address of the web app, which forwards `/api` and the
SignalR hub to the API.

```sh
dotnet run --project src/Autobots.Cli -- login --server https://autobots.example.com
dotnet run --project src/Autobots.Cli -- bots
dotnet run --project src/Autobots.Cli -- chat Helper "What is on my calendar today?"
```

## Sign in

- `autobots login --server <address>` asks for an API key (make one in **Settings > API keys**). The prompt does not
  show the key. A script can give the key on standard input: `autobots login --server <address> < key.txt`.
- `autobots login --server <address> --device` shows a code. Open `<address>/device`, enter the code and select
  **Allow**. The server makes an API key named "CLI" for the CLI.
- The CLI keeps the server and the key in `~/.autobots/cli.json`. On Linux and macOS only the user can read the file.
- `autobots logout` deletes the file. Revoke the key in **Settings > API keys** to end it on the server too.

The CLI never polls for the device code. Each token request waits on the server until a signal says the code was
allowed or denied, for at most 50 seconds; then the CLI asks again. The code expires after 10 minutes.

## Commands

| Command | What |
| --- | --- |
| `bots [--space <name>]` | Lists the bots as `space / bot - description`. |
| `chat <bot> <message> [--space <name>]` | Starts a new chat with the bot, sends the message and prints the reply while the bot writes it. Tool calls show as `[tool name]` on standard error. |

`chat` ends with exit code 0 when the reply is complete, 1 when it failed, 2 when the bot waits for an approval (open
the chat in the web app), and 130 when you press Ctrl+C, which also stops the reply on the server.

## Server side

- The web app forwards `/api/*` only when the request has an `Authorization` header, and it removes cookies, so a
  page on another site cannot use the cookie session of a browser through this route.
- `/api/auth/device/start` and `/api/auth/device/token` need no header. `/api/auth/device/decide` needs a signed-in
  person; the web app calls it from the `/device` page.
- `device_logins` keeps the hash of the device code, the user code, the state and, after **Allow**, the new key under
  Data Protection until the CLI takes it once.
