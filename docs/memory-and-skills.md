# Memory and skills

## Memory

A bot keeps short facts between chats. A fact belongs to one bot, or to the whole space (shared memory). The facts
live in the `memory_entries` table.

| Tool | Notes |
| --- | --- |
| `memory_write` | Saves one fact of 1 to 1,000 characters. `scope` is `bot` (default) or `space`. A repeat of a saved fact adds no second row. |
| `memory_search` | Finds facts by their words (Postgres full-text search, `simple` configuration), best match first. A fact that contains the query as text also matches. At most 50 facts. |
| `memory_forget` | Deletes a fact by its exact text. Case does not matter. |

Each run adds the 50 newest facts of the bot and its space as a system message after the bot instructions
(`MemoryPrompts.Recall`). The list changes only when a fact changes, so the cached prefix stays stable between runs.

The Memory page of the web app (`/memory`) shows the shared facts and the facts of each bot. A person can add and
delete facts there. The API is `GET/POST /api/spaces/{id}/memory` and `DELETE /api/spaces/{id}/memory/{factId}`.

## Skills

A skill is written steps for a task: a name, a description of when to use it, the steps, and text files (at most 20
files of 100,000 characters). A skill belongs to a space. A person attaches it to bots.

A bot with attached skills gets the tool `load_skill`. Its description lists the skills by name and description. When a
task matches, the model loads the skill and gets the steps and the files. The chat shows the `load_skill` call, so a
person sees which skill loaded. A bot without skills does not see the tool.

The Skills page of the web app (`/skills`) adds skills with files, attaches them to bots and deletes them. The API is
`GET/POST /api/spaces/{id}/skills`, `DELETE /api/spaces/{id}/skills/{skillId}` and
`PUT/DELETE /api/spaces/{id}/bots/{botId}/skills/{skillId}`.

## Not ported

Memory providers (Supermemory, Honcho and others), recall by meaning, the open work list, skills from GitHub or plugins,
`/` to pick a skill, and teach a task by showing it.
