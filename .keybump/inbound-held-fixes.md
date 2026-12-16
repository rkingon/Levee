---
bump: patch
---

## Levee.Inbound
- **A held connection's namespace names its holder by digest:** its SHA-256 in hex, so a holder of any length keeps its
  deliveries, cursor and claim under the inbox's unique indexes, where a long one made its delivery unkeepable. The receipt keeps
  the holder itself.
- **A poll's page is kept under the child table's policies as they are:** the table is held against a change to them before
  it's proven, so holding it by holder while a page is kept never reads a sibling's child as agent 7's.
- **A sibling's or another owner's child, held by another transaction, holds back no poll:** a page's lock takes only the rows
  that can fit its connection's binding.
- **An inbox whose `bound_holder` was changed by hand doesn't start:** the start check names the column's shape (not `text`, or
  `not null`), where every unheld webhook was answered 503; reinstalling the module puts it back.

## Docs
- **[An agent's own connection](docs/inbound.md#an-agents-own-connection):** a row given back to an agent it had before is that
  agent's connection again; a different account is a new row. A source switched from settings named by Guids ends its pending
  deliveries `inbound.attempts_spent`. A held root is read in three snapshots as it's accepted.
