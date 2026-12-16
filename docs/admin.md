# Admin area

The admin area shows the whole install at `/admin`. Only an admin of the install can open it; a normal account gets
403, and each API call checks the same right.

## Who is an admin

`accounts.is_admin` holds the right.

- The first account of an install becomes its admin at sign-up.
- When the migrator runs on an install that has accounts and no admin, it makes the oldest account the admin.
- An admin can make another account an admin, or remove the right, in **Admin > Accounts**. An admin cannot remove
  their own right, so the install always keeps an admin.

The `install-admin` policy reads the flag from the database on each request, so a change works at once.

## Lists

Each list shows the newest 200 rows.

| Tab | What | Action |
| --- | --- | --- |
| Accounts | Email, name, number of spaces, created | Make admin, remove admin. Search by email or name. |
| Spaces | Name, owner, members, bots, created | Search by name. |
| Runs | State, bot, space, account, lease holder and lease end, trigger, created | Filter by state. |
| Computers | Bot, space, provider, kind, state, last used | |
| Experiments | Key and variants | Turn on, turn off. |

## API

All routes need the `install-admin` policy.

- `GET /api/admin/accounts?q=`, `PUT /api/admin/accounts/{id}/admin` with `{ "isAdmin": true | false }`
- `GET /api/admin/spaces?q=`
- `GET /api/admin/runs?status=`
- `GET /api/admin/computers`
- `GET /api/admin/experiments`, `PUT /api/admin/experiments/{key}` with `{ "enabled": true | false }`

## Not ported

Delete or suspend an account, stop a run or a computer from the admin area, audit log.
