---
bump: patch
---

## Levee.Identity
- **Webs' refreshes at once no longer exhaust the identity login's pool:** a web's refresh holds a connection in its
  session's turn while its checks take another, as the sweep, a consent's turn and a way in removed under its lock do; each
  is now admitted before it takes the first, one fewer at once than sign-in's pool, so at a ceiling's least
  (`Postgres:Logins:identity:MaxConnections=3`) they take turns instead of all waiting until Npgsql's timeout. An earlier
  release's guest promoted in place by the sweep ends its sessions on the promotion's own connection.
- **A web's session read is one statement:** the web's client registration and its session together, the session only
  beside the stored secret the client's was last found to match; a secret rotated or a client removed is still refused at
  once on every replica.
- **A web's session read, and a refresh answered as before, dispose their reader once:** a replica that hadn't yet checked
  a web's secret could, under concurrent reads, consume another request's reader on the pooled connection it had let go,
  failing that request (a web answered `session.unavailable` or `guest.unavailable` until it asked again).
