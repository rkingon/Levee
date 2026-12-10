---
bump: patch
---

## Levee.EntityFrameworkCore
- **A child polled per row is one its model's query takes, its query filters with `where` or without:** a child left without
  a `where` was read past its entity's global query filter, so a row the model hides (a retired number) was listed and polled,
  and supplying a `where` changed which children existed.
