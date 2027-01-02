# AI connections (MCP)

An admin makes a connection in **Settings, Administration, Connect AI**. The app then answers the Model Context Protocol at `/mcp`
(Streamable HTTP, JSON answers, no session).

- **Key:** `Authorization: Bearer axai_…`, or `/mcp/k/axai_…` for programs that take only an address. Only its SHA-256 is stored, and
  the key is taken out of the path before the request log. A proxy in front of the app may still log it, so prefer the header.
- **Who it is:** the admin who made it, in that one company, through the same filters, locks, validation and audit as their clicks.
  It stops when it is paused or ended, when the person is switched off, leaves, is no longer an admin, or changes their password.
- **Levels:** `read` opens pages; `write` also enters, edits, approves and pays; `all` also deletes, unapproves, cancels.
- **Never by an AI:** sign-in, passwords, members, rights, invitations, the super admin console, AI connections (`AiGate.ForPeople`).
- **Tools:** `guide`, `find`, `open`, `report`, `submit`, `delete`. `find` reads the app's own routes, so a new page is known by itself.
- **Limit:** 120 messages a minute for each connection, counted in each server's memory.

Code: `src/Accountix.Web.Shared/Ai/`. Tests: `AiServerTests`, `ConnectAiTests` and the browser test in `FindAndBillTests`.

**When you add a page:** if it gives access (a login, password, role or right), make sure `AiGate.AccessDoors` matches its address.
If it deletes or undoes something, give it an address or an `action` value that says so (`delete`, `cancel`, `unapprove`, …).
