---
bump: patch
---

## Levee.EntityFrameworkCore
- **A connection, and a child polled per row, is a row its model's query takes, its query filters with `where` or
  without:** a root or child left without a `where` was read past its entity's global query filter, so a row the model hides
  (a line turned off, a retired number) was a connection a delivery was accepted for and a poll read, or a child listed and
  polled, and supplying a `where` changed which existed.
