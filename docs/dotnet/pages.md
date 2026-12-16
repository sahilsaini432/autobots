# Pages and file storage

## Object store

Files that the app keeps go through `IObjectStore` (`src/Autobots.Data/Storage`). A key is a path such as
`pages/<id>/pictures/chart.webp`. `DiskObjectStore` keeps the files under `DATA_DIR`; a key cannot leave that folder,
and a write goes to a temporary file first, so a reader never sees half a file. An S3 provider can implement the same
interface later.

| Prefix | What |
| --- | --- |
| `attachments/<space>/<id>` | Chat files. The layout is the same as before the object store, so files that exist stay readable. |
| `pages/<page>/pictures/<name>.webp` | Page pictures. They are removed with the page. |

## Pages

A bot makes a page for anything that reads better as a page than as a chat message. A page belongs to the person of
the chat that made it, and it keeps its versions in `page_versions`.

| Tool | Notes |
| --- | --- |
| `page_create` | Makes a page with a title and Markdown content (at most 200,000 characters). |
| `page_update` | Saves a new version of a page of the chat. The link and the pictures stay. |
| `page_read` | Returns the title, the version, the picture names and the Markdown. |
| `page_picture` | Adds a picture from a public web address or a file on the bot computer. It is stored as a still WebP of at most 1600 px. A page holds at most 24 pictures; the same name replaces one. |

The content is Markdown with raw HTML off. Two fenced blocks are special:

- `chart`: JSON `{"type":"bar"|"line"|"pie","title":"...","labels":[...],"series":[{"name":"...","values":[...]}]}`.
  The browser draws it as SVG (`wwwroot/js/pages.js`).
- `mermaid`: a Mermaid diagram. The browser loads Mermaid from `wwwroot/lib/mermaid` only when a page has a diagram.

A picture is `![text](picture:<name>)`.

## Web app

- The chat shows a page card for each `page_create` and `page_update` call. The card opens the page.
- `/pages/<id>` shows the page full screen with its chat below. The page reads its content again when the chat
  changes (the content-free signal of the chat), so an update shows at once.
- **Share with a link** makes the public link `/p/<token>`. **Stop sharing** turns it off. A new share makes a new
  link.
- `/pages` lists the pages of the account.

## API

- `GET /api/spaces/{id}/pages`, `GET /api/spaces/{id}/pages/{pageId}`, `DELETE /api/spaces/{id}/pages/{pageId}`
- `POST /api/spaces/{id}/pages/{pageId}/share` with `{ "shared": true | false }`
- `GET /api/spaces/{id}/pages/{pageId}/pictures/{name}`
- Without sign-in: `GET /api/public/pages/{token}` and `GET /api/public/pages/{token}/pictures/{name}`

## Not ported

S3, PDF download, sharing with specific people, comments and review, page ticks and notes, rename and pin.
