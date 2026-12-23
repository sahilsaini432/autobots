# Tools and approvals

A bot can call tools during a run. A person or the approval model can decide on a call before it runs.
The code is in `src/Autobots.Agent` (`Tools/`, `RunExecutor.Tools.cs`, `ApprovalDecisions.cs`).

## Tools

- A tool implements `ITool`. Its model-facing text is in a `*.ToolDefinition.cs` file.
- `ToolRegistry` holds all tools. The model sees only tools with `IsAvailable` set to true.
- Built-in tools:

| Tool | Notes |
| --- | --- |
| `web_fetch` | Reads a public page as text. It refuses loopback, private and link-local addresses, also after a redirect. |
| `web_search` | Off until a provider exists. Set `Search:SearxngUrl`, or register an `IWebSearchProvider`. |
| `memory_read`, `memory_write` | A first version. They read and add rows of `memory_entries` for the bot. |
| `shell`, `read_file`, `write_file`, `list_files` | The Docker computer of the bot. See [computers](computers.md). Off until `Sandbox:Provider` is `docker`. |
| `<integration>__<tool>` | The tools of the MCP servers that are attached to the bot. See [MCP integrations](mcp-integrations.md). |
| `find_extensions` | Finds skills and MCP servers by name. It reads only and never installs. |
| `install_skill` | Installs a skill from one of four sources and attaches it to the bot. `AsksFirst` is true, `Timeout` is 180 seconds and `ToolsChanged` is true. |
| `install_mcp_server` | Installs an MCP server and attaches it to the bot. `AsksFirst` is true, `Timeout` is 240 seconds and `ToolsChanged` is true. |
| `post_to_group` | Opens a new group chat and starts the tagged bot or the lead. See [groups](groups.md). |

## Tool call state

A call is one `tool_call` block in the message of the bot. The block holds all state, so a process that takes over continues.

`pending` -> (`awaiting` -> approved or denied) -> `done`, `denied` or `error`.

Each turn that has calls ends the turn. The executor then resolves the calls one by one. The model reads the results in the next turn.
A run can do at most `RunOptions.MaxToolRounds` turns with calls in one attempt.

## Approvals

1. The bot setting "ask first" for a tool is a row in `bot_tool_settings`. A tool without a row runs at once.
   Set it with `PUT /api/spaces/{id}/bots/{botId}/tools/{name}` and `{ "askFirst": true }`, or in the bot form.
2. A call to such a tool adds an `approvals` row and sets the block to `awaiting`.
3. If the `approval` model role has a model, it answers `APPROVE`, `DENY` or `ASK` once for each call of a tool
   without `AsksFirst`. `ASK`, an error or no model means a person decides.
4. For a person, the run goes to `waiting`. The backup job is deleted and the lease is released, so no process holds the run.
   The chat page shows an approval card with Approve and Deny.
5. `POST /api/spaces/{id}/approvals/{approvalId}/approve` or `/deny` records the decision. It locks the run row,
   sets the run to `queued`, adds a backup job and wakes the run at once. Only the owner of the chat can decide.
   The same decision twice is safe. The opposite decision is a 409.
6. The executor locks the run row before it sets `waiting`, so a decision cannot arrive between its check and its wait.

- `AsksFirst` is a property of a tool. The default is false. `install_skill` and `install_mcp_server` set it to true.
  A row in `bot_tool_settings` overrides the default for a chat in the app. A messaging chat always asks for a tool
  with `AsksFirst` set to true. A row cannot turn it off there. A group chat always asks for a tool with `AsksFirst`
  set to true. A row cannot turn it off there.
- The approval model does not decide on a tool with `AsksFirst` set to true. A person decides such a call.
- `Timeout` is a property of a tool. Null uses `RunOptions.ToolTimeout` (60 seconds).
- `ToolsChanged` is a flag of `ToolOutput`. The executor reads the tools of the bot again after a call with the flag set.
  Both install tools set it, because an install adds tools.

## Checkpoint

`runs.checkpoint` pins the model for each role (`main`, `approval`): the connection id and the model id.
A run that resumes after a wait uses the same models, also if the role settings change meanwhile.
