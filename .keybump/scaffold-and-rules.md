---
bump: minor
---

## Upgrading
- **An app's `AGENTS.md` from an earlier `dotnet levee new`** still names the version it was scaffolded at, and copies text
  of that version's brief: nothing reads it as Levee's, but an agent may. Delete the version and the two copied paragraphs,
  or leave the file as it is; `dotnet levee brief` is always the pinned version's.

## Levee
- **`IdentitySender.Subject`** (`levee.identity`): the subject Levee.Identity sends the app's operations as, beside
  `InvitationSender.Subject` and `WebhookSender.Subject`, so the access policy grants sign-in's operations to
  `SystemPrincipal { Subject: IdentitySender.Subject }` and a typo no longer compiles
  ([the decision](docs/decisions/levee-identitys-own-subject-named.md)).
- **An app built through a symlinked path** (macOS's `/tmp`) has its `.editorconfig` applied as through its real path:
  Levee's build hands the compiler each `.editorconfig` by its real path too, as the compiler names the sources, so a
  `dotnet ef` migration is generated code there too ([the decision](docs/decisions/the-scaffolds-migrations-glob-through-a-symlink.md)).

## Levee.Cli
- **`dotnet levee new` writes nothing version-bound into `AGENTS.md`:** no version and none of the brief's own text; it
  sends an agent to `dotnet levee brief`, which the pinned tool prints
  ([the decision](docs/decisions/an-upgraded-apps-agents-md.md)).

## Levee.Analyzers
- **LEVEE017 says what the roles hold:** nothing that ships references a Tool, and a pipeline test may, to run its verbs in
  process ([the decision](docs/decisions/a-tool-verb-tested.md)).

## Docs
- **A Tool's verb, tested** ([Testing](docs/testing.md#a-tools-verb-tested)): the Tool's own code run in process from a
  pipeline test that references it.
