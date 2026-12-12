# Levee

Levee is opinionated on purpose. It makes the architecture decisions for you, enforces them in the build and the
database, and leaves you the product.

> **Pre-release.** Out for feedback from the apps migrating onto it. Everything may change.

The decisions it makes, each held by a build error with its fix or refused by Postgres:

- **One pipeline:** every call, from every client and every job a handler enqueues, is a declared operation: authorize,
  scope, run, audit, commit.
- **Roles:** each project declares its DDD role, and the build holds its references and its code to it.
- **Aggregates with child rows,** changed only through their root and versioned as one.
- **Postgres and row-level security:** a transaction per operation, read-only unless declared, held to its scope.
- **An audit on every write,** in the operation's own transaction, redacted, append-only.
- **Jobs as operations,** enqueued in their caller's transaction and run through the same pipeline.
- **Vendors behind ports,** through a typed client whose every action is safe to send again.
- **Failures as values,** declared per operation; a throw is a bug, answered `internal`.

Where the choice is yours, there's one hook for it: who may do what (`IAccessPolicy`, `IAdmission`), who the caller is,
which adapter serves a port, your public API, and your domain. [Why Levee](docs/why.md) has the whole stance.

## Install

```sh
dnx levee.cli --prerelease new Acme.Billing   # a project per role, one operation end to end, restored and built
cd Acme.Billing
dotnet levee brief                            # what an agent reads before designing anything
dotnet levee docs                             # every page and section, as markdown, from the version the app pins
```

Or, if `dnx` isn't on your PATH: `dotnet tool exec levee.cli --prerelease new Acme.Billing`. `dnx` is
`dotnet tool exec` for short (.NET 10 SDK). Pinned to a release:
`dotnet tool exec levee.cli@<version> new Acme.Billing`. Either way the app's tool manifest pins the version that ran.
[The quickstart](docs/quickstart.md) has the flags.

## An operation

<!-- snippet: operation-contract -->
```csharp
[Operation("notes.create", "member", Summary = "Writes a note.", Effects = Effects.Write, Idempotency = Idempotency.Conflicts,
    Errors = ["notes.too_long"])]
public sealed record CreateNote(Guid Id, string Tenant, string Text) : IOperation<NoteView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("tenants.list", "platform-admin", Summary = "Every tenant.", Platform = true)]
public sealed record ListTenants : IOperation<IReadOnlyList<TenantView>>;
```
<!-- end-snippet -->

<!-- snippet: operation-handler -->
```csharp
internal sealed class CreateNoteHandler(INotes notes) : IOperationHandler<CreateNote, NoteView>
{
    public async Task<Result<NoteView>> HandleAsync(CreateNote operation, OperationContext context, CancellationToken ct)
    {
        if (operation.Text.Length > Note.MaxLength)
        {
            return Error.Validation("notes.too_long", $"A note holds at most {Note.MaxLength} characters.");
        }
        var note = Note.Create(operation.Id, operation.Tenant, operation.Text, context.Now);
        await notes.AddAsync(note, ct);
        return new NoteView(note.Id, note.Text, note.CreatedAt);
    }
}
```
<!-- end-snippet -->

The handler never saves: one that calls `SaveChanges` fails the build with LEVEE004 and the shape to write instead.

## Packages

<!-- generated: packages -->
| Package | |
|---|---|
| `Levee` | The core: a catalog of declared operations, one pipeline, the contract wire, and the generator and analyzers that hold them. |
| `Levee.EntityFrameworkCore` | Levee's unit of work on EF Core and Postgres: one transaction per operation, read-only when declared, scoped by row-level security, audited; a [Cached] read's result kept until a write in its partition commits. |
| `Levee.Oxbow` | Oxbow enlisted in Levee's unit of work: every job inserted in the operation's transaction, and operations themselves as jobs. |
| `Levee.S3` | A product-event drain into S3, or a store that speaks its API: each batch one JSON Lines object keyed by the batch, so a retry overwrites it. |
| `Levee.AspNetCore` | Levee's catalog over HTTP: every operation at POST /ops/{name}, no logic of its own; and an app's public API, its routes answered by the dispatcher and documented as OpenAPI from the same contract. |
| `Levee.Identity` | Sign-in composed into the Host the same way every time: ASP.NET Core Identity's users and OpenIddict's server, their tables a context and a role of their own, and the token's claims made the app's principal by generated code. |
| `Levee.Client` | A typed client for a Levee platform's /ops: send an operation, get its Result, over HTTP, typed by a Contracts project's catalog, or a web's over every one it references. |
| `Levee.Web` | A web's plumbing: Razor components rendered on the server, htmx with idiomorph, Vite run by dotnet watch and built by dotnet publish, a theme the server emits, live pages over a subscription, and scripts as light-DOM elements, held by rules in the build and in Vite. |
| `Levee.Http` | Outbound provider calls for a Levee platform's adapters: a typed client per vendor through IHttpClientFactory, each action safe to repeat by nature or by the vendor's idempotency key, so retries are Levee's, the vendor's failures as Levee's, an event per attempt, and a vendor's OAuth 2.0 client-credentials token had, kept and had again. |
| `Levee.Mcp` | Levee's catalog over MCP: a tool per operation, through the dispatcher, no logic of its own. |
| `Levee.Cli` | dotnet levee: print an agent's brief, scaffold a Levee app, generate operations and vendors' adapters, list and publish the catalog and hold the build to it, print the database's schema and grants. |
| `Levee.Testing` | Postgres for an app's pipeline tests as production has it: Levee's schema run by the owner, the app connected as a role that owns nothing and doesn't bypass row-level security, a scope's billed vendor sends read as that role; an in-memory recorder of billed vendor sends, a fake of a vendor's wire under its provider's own pipeline, for a test of an adapter; and a web's signed-in session, for a test of what its pages send. |
<!-- end-generated -->

## Read more

The docs are at <https://rkingon.github.io/Levee/>, and each release's at `https://rkingon.github.io/Levee/v/<version>/`.
An agent reads them from the tool, as markdown, at the version the app pins: `dotnet levee brief` first, then
`dotnet levee docs <page>#<heading>` for the section a need names.

- [Quickstart](docs/quickstart.md) and [the shape of an app](docs/shape.md)
- [The rules](docs/rules.md), each with why, the shape it refuses and the one to write
- [Decisions](docs/decisions/): what apps asked for, what Levee did, and why, including what it declined
- [The changelog](https://github.com/rkingon/Levee/blob/main/CHANGELOG.md), its earlier releases in [docs/changelog](https://github.com/rkingon/Levee/tree/main/docs/changelog)
- [Working on Levee](https://github.com/rkingon/Levee/blob/main/AGENTS.md), [writing its docs](https://github.com/rkingon/Levee/blob/main/docs/contributing.md), [releasing](https://github.com/rkingon/Levee/blob/main/RELEASING.md)

```sh
dotnet build Levee.slnx
dotnet test Levee.slnx      # the integration tests need Docker
dotnet pack Levee.slnx -c Release -o artifacts
```
