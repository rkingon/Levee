---
bump: patch
---

## Levee.Analyzers
- **LEVEE127's fix for an unanswered status names `AnswersJson`,** with the body the adapter reads, beside `Answers`.

## Docs
- **[Testing](docs/testing.md#you-write):** the docs' app holds its `Member` to a tenant; a new app's member is a person
  the fixture makes a member (`pipeline.MemberAsync`), refused another tenant `scope.member`. `LeveeSchema` stays on
  beside the app's first migration, which adds Levee's schema all the same.
- **[Inbound](docs/inbound.md#you-write):** where `Oxbow.DataProtection`'s version is read from.
