---
bump: patch
---

## Levee.Inbound
- **A delivery's job starts as the delivery commits:** a webhook's, a poll's and a held socket's jobs are inserted by
  Oxbow's own insert, which wakes their queue, where Levee's SQL inserted them with no NOTIFY and an idle queue left each
  waiting for its poll (`FetchPollInterval`, a second by default).

## Repository
- **No SQL of Levee's writes Oxbow's job table or names its channels:** `OxbowWritesTests` (in `Levee.Docs.Tests`) reads
  every string of the packages and refuses an insert, update or delete of the job table, or a channel of Oxbow's, written
  by hand, naming the function of Oxbow's to call; each exception stands where it says, with its reason.
