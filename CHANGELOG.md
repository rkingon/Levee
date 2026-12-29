# Changelog

## 0.31.0 (2026-12-29)

An app's emails can be written as Razor components, set up by one command. `dotnet levee generate emails`, or `new --emails`, writes a project of templates on Mailboat, registers its renderer and holds each email to an accepted snapshot; the app references Mailboat itself, and no package of Levee's does.

### Levee.Cli
- **`dotnet levee generate emails`, and `new --emails`:** the app's emails as Razor components, on
  [Mailboat](https://github.com/rkingon/mailboat): `src/<App>.Emails` with a layout, a stylesheet and a first email (the
  sign-in code where a Host serves sign-in), its renderer registered by the Adapter project, a unit test holding each
  email to its accepted snapshot, and Mailboat's packages and tool pinned. The app references Mailboat itself; no package
  of Levee's does.
- `new`'s questions ask about emails, after sign-in, and the sign-in code's stub names the command.

### Docs
- [An email's templates](https://github.com/rkingon/Levee/blob/main/docs/providers.md#an-emails-templates), and its need in the brief.

## 0.30.0 (2026-12-29)

A record that several modules' contracts carry, an address, is declared once. Marked `[SharedRecord]` in a Contracts project the others reference, it's one declaration, one type in the catalog and in each generated client, and one mapper to the domain's own type, where each module declared its own before.

### Levee
- **`[SharedRecord]`:** a record (or a choice of them) in a Contracts project that operations of the Contracts projects
  referencing it carry as their own, so an address every module's contracts write is one declaration, one type in
  `catalog.json` and in each generated client, and one mapper to the domain's
  ([guide](docs/value-objects.md#a-record-several-modules-carry), [decision](docs/decisions/a-record-several-contracts-carry.md)).

### Levee.Analyzers
- **LEVEE104 takes a `[SharedRecord]` of another Contracts project,** and judges each where it's declared, carried by an
  operation there or not; every record it carries is marked too. The start check admits the same. A record unmarked, or marked
  outside Contracts, is refused as before.
