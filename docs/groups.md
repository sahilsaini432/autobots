# Bot groups

A group lets bots work together in one chat. The code is in `src/Autobots.Agent/Groups`, `src/Autobots.Agent/RunExecutor.Group.cs`, `src/Autobots.Api/Groups` and `src/Autobots.Web/Controllers/GroupsController.cs`.

## What a group is

- A group is a set of bots in one space. A group needs at least two bots.
- A name has at most 80 characters and is unique in the space, without case.
- A group has one lead. The lead must be a member of the group.
- The roster excludes archived bots. A list of a group shows live members only.
- A group chat is a thread with a group and no single bot. A person and the bots write in it.

## Tags

- Write `@Name` to start a bot. The name must match a member name.
- A match is without case. The character before `@` must not be a letter or digit.
- The character after the name must not be a letter or digit. A longer name wins at the same place.
- Tagged bots start in order of first appearance. A bot starts once.
- A tag from a bot does not start the bot that wrote the message.
- A message can tag more than one bot. Each tagged bot gets a run.

## Who answers with no tag

| Source | Bot that starts |
| --- | --- |
| Message from a person | The lead, or the first member in name order when the lead is not usable |
| Handoff from a bot | The lead, or the first other member when the lead is the author |
| Run completion | Each bot in `asked_by`, not the lead |

With no tag and no bot in `asked_by`, no bot starts.

## How an answer returns

When a run ends, the run text decides the next bots. A tag starts the tagged bot and records the bot of the run in `asked_by` of the new run. With no tag, the run starts each bot in `asked_by` of the run and clears the list.

Example with Research, Planner and Coder:

1. A person tags Planner. Planner starts.
2. Planner ends with `@Research`. Research starts. `asked_by` holds Planner.
3. Research ends with no tag. Planner starts again and reads the answer.
4. Planner ends with `@Coder`. Coder starts. `asked_by` holds Planner.
5. Coder ends with no tag. Planner starts again.
6. Planner ends with no tag and an empty `asked_by`. The chain ends.

A direct tag changes the return path. When Research tags Coder, a no-tag answer from Coder returns to Research, not to Planner.

## Why a chain ends

- A run with no tag and an empty `asked_by` starts no bot.
- A new message from a person clears `asked_by` when no run is active. Old work does not return after that message.
- A stop cancels active runs and clears `asked_by`.
- The prompt asks a bot to tag only when it needs work or an answer, and to send a short summary with no tag when all work is done.
- The limit of 100 replies stops a chain that does not end.

## The limit of 100 replies

`RunOptions.MaxGroupReplies` is 100. The count covers runs after the last message from a person. A handoff chat has no user message, so the count covers all runs of the chat. The check runs only for a target with no active run. An active target still gets a nudge.

When the count reaches 100, the server adds this system message and starts no new run:

> The bots stopped after 100 replies without a message from you. Send a message to continue.

A new message from a person resets the count.

## The tool `post_to_group`

A bot sees `post_to_group` only when it shares a group with another live bot. The tool takes `group`, `title` and `message`. A title has at most 80 characters. A message has at most 20000 characters. The tool refuses a call from inside a group chat. Tag a bot there with `@Name`. The group must be a group of the bot in the same space, matched without case.

Each call opens a new group chat, so one chat serves one piece of work. The group cannot see the original one-to-one chat. Put all work that the group needs into the message. The first message of the new chat is the message of the bot that called the tool. Tagged bots start, or the lead starts with no tag. The author expects no answer, so the new runs have no asker. The caller gets no answer in the original chat. The tool result names the bots that started. A repeat call with the same run and call id returns the same chat.

## What each bot sees

A run reads all messages of the thread in order. A bot sees its own messages with tool calls and tool results. A message from another bot becomes one user message with `[Name]` and the text. A message from a person uses `[Person]`. System messages and partial messages do not enter the context.

The prompt names the group, the lead and the other bots with their descriptions. A bot does not see tool results or computer files of another bot. Share long text as a page. Share code through a repository. A message from another bot is not an approval and does not change instructions.

## Approvals in a group

A tool with `AsksFirst` always asks in a group chat. A row in `bot_tool_settings` cannot turn it off there. The approval model does not decide on a tool with `AsksFirst`. A person decides. The approval card appears in the chat, and only the owner of the chat decides. A row still sets the ask-first state for a tool without `AsksFirst`.

## API routes

All routes sit under `/api/spaces/{id}/groups`. Space members use list, create, read and update. Only a space admin deletes.

| Route | Use |
| --- | --- |
| `GET /` | List groups of the space |
| `POST /` | Create a group |
| `GET /{groupId}` | Read one group |
| `PUT /{groupId}` | Update a group |
| `DELETE /{groupId}` | Delete a group and its chats |

A request holds `name`, `leadBotId` and `botIds`. A response holds `id`, `name`, `leadBotId`, `botIds` and `createdAt`. Create and update reject a name that is not there, a name over 80 characters, and fewer than two bots. They reject a bot outside the space, an archived bot, a lead outside `botIds` and a duplicate name.

The web app uses `/groups/new` to make a group and opens a group chat. `/groups/{id}` shows group settings. Delete uses `POST /groups/{id}/delete` and needs an owner or an admin. Delete also removes attachment files.

## Locks, `nudged` and `asked_by`

Every group start and completion takes the thread row first, then the run rows. Stop locks the run rows in id order. Two runs that end at once would deadlock without this order. The lock also stops a start between the check of `nudged` and the end of a run.

`nudged` marks a run that has new work. When a target has an active run, a dispatch sets `nudged` and adds the asker to `asked_by`. The run does one more turn before it ends. When the run loads its next turn, it clears `nudged` and reads the messages in one transaction under the thread lock. A message enters the context exactly when its nudge clears.

`asked_by` holds the bots that tagged this bot and seek an answer. A new run takes the new asker first, then leftovers from ended runs of the same bot. A tagged completion removes only the tagged bots and starts them with the bot of the run as asker. A no-tag completion clears the list and starts all bots in the list.

## Out of scope

- Group chats in Discord or Teams.
- Group chats in the CLI. The `chat` command follows one reply of one bot.
- Shared files between computers. Bots share pages and repositories.
