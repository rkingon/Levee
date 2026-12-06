---
bump: patch
---

## Docs
- **Every open decision decided:** each is slotted into 0.9.0, held or declined, with why. The correctness gaps audits
  and trials found (nullability inside a result's collections, a retired name in what a process keeps, writes past the
  unit of work held to the version, a vendor key made where it's sent, a link's token checked by its handler, and the
  rest) are 0.9.0's, under a section of their own; the feature requests are held, each with what the app writes today and
  what reopens it; reserving the `Levee.` package prefix is held as the maintainer's account action, not a release's;
  Oxbow's client-only mode and its control messages are declined, Oxbow's to change.
- **[The roadmap](docs/roadmap.md#090) is what's next:** the sections of the releases that shipped leave it, and 0.9.0
  takes what 0.8.0's sign-in left: an external login linked to an account that exists, an abandoned registration
  removed, a guest beyond one browser, a founding that sees everything written, an invitation's email whatever becomes
  of its inviter; and a vendor polled into the inbox, an adapter whose actions act scaffolded.
- **The docs' example app in the scaffold's shape** (`dotnet levee new --composition`): Composition registers the
  operations, the unit of work, the jobs, the drains, the inboxes and the access policy, and holds the principals; the
  Host calls it, sets up sign-in and maps its surfaces. The pages that show them say where each goes
  ([Operations](docs/operations.md#you-write), [Security](docs/security.md#you-write), [Sign-in](docs/sign-in.md#an-external-provider)).
- **The brief, tightened:** the same shapes in fewer words, leaving room under its size for what's next.
