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

A skill is written steps for a task: a name, a description of when to use it, the steps, and files. The files can be
text or binary, such as scripts. `SkillPackage` sets the limits: a name of 1 to 80 characters, a description of up to
1,024 characters, instructions of 1 to 100,000 characters, at most 200 files of 2,000,000 bytes in one skill, and at
most 5,000,000 bytes and 20 skills in one source. A `SKILL.md` file marks one skill folder. A skill belongs to a
space. A person attaches it to bots.

A bot with attached skills gets the tool `load_skill`. Its description lists the skills by name and description. When
a task matches, the model loads the skill. The chat shows the `load_skill` call, so a person sees which skill loaded.
A bot without skills does not see the tool. What the tool returns depends on the bot:

- A bot with a computer gets the instructions, the list of file paths, and the note that the files are in
  `~/.agents/skills/<slug>` on the computer. The bot reads the files with its own file tools.
- A bot without a computer gets the instructions and the file contents. A binary file shows as
  `[binary file, not shown]`. The file contents of one call stay within 100,000 characters.

`install_skill` installs one skill for the bot and asks a person first. Give exactly one source: `library_name` for a
skill in the library of the space, `github` for a public GitHub source (owner/repo, a github.com address, or a source
from `find_extensions`), `chat_file` for a file attached in the chat, or `computer_folder` for a folder on the computer
of the bot. The approval card shows the full source.

The Skills page (`/skills`) and the bot form (`/bots/{BotId}/skills`) offer three sources for skills: a zip file, a
folder of files, and a public GitHub repository. The routes are `POST /api/spaces/{id}/skills/package` for the zip
and `POST /api/spaces/{id}/skills/github` for the repository. A zip import rejects links. The GitHub import reads
only public repositories through api.github.com and raw.githubusercontent.com; no code of the repository runs. An
install reports the skills that it added and the skills that it skipped. A skill with a name that exists already is
skipped; delete the old skill first to replace it. Add a skill from a terminal with `autobots skills add <source>`.

The Skills page adds skills with files, attaches them to bots and deletes them. The API is
`GET/POST /api/spaces/{id}/skills`, `DELETE /api/spaces/{id}/skills/{skillId}` and
`PUT/DELETE /api/spaces/{id}/bots/{botId}/skills/{skillId}`.

## Not ported

Memory providers (Supermemory, Honcho and others), recall by meaning, the open work list, plugins,
`/` to pick a skill, and teach a task by showing it.
