---
bump: patch
---

## Docs
- **[Registered clients](docs/sign-in.md#registered-clients) and
  [a client at the parent level](docs/decisions/a-client-at-the-parent-level.md):** a call naming a project outside its
  organization is answered `scope.parent`, the code `LeveeErrors.ParentElsewhere` is.
