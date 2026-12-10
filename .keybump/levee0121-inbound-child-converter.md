---
bump: patch
---

## Levee.EntityFrameworkCore
- **A child its converter can't read no longer holds back its siblings' poll:** a root polled per child reads a row through
  the model's mapping only once its query (query filters and `where`) takes it and its owner fits, so a retired row holding a
  value its converter refuses stops no other child; a page is kept only while the rows its accept held still qualify
  ([decision](docs/decisions/a-child-a-converter-cant-read-holds-back-its-siblings.md)).
