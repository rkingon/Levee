# Quickstart

Start with the .NET 10 SDK. One line scaffolds an app: a project per role, one operation end to end, building clean.

<!-- runs: quickstart -->
```sh
dnx levee.cli --prerelease new Acme.Billing
cd Acme.Billing
```

Or, if `dnx` isn't on your PATH (Homebrew's SDK keeps it out): `dotnet tool exec levee.cli --prerelease new Acme.Billing`.

`dnx` is `dotnet tool exec` for short: it runs the CLI without installing it, here the newest release (`--prerelease`
while Levee has no stable one). Pinned to a release:

```sh
dotnet tool exec levee.cli@<version> new Acme.Billing
```

Or installed, in a tool manifest of the directory's own (`--version <version>` in place of `--prerelease` for a release of your choosing):

```sh
dotnet new tool-manifest
dotnet tool install levee.cli --prerelease
dotnet levee new Acme.Billing
cd Acme.Billing
```

Either way, `new` pins the app's tool manifest and packages to the version that ran, then restores and builds, so from
then on `dotnet levee` inside the app is the version it was made with. Just after a release, the newest can still
resolve the one before it, from NuGet's local cache of the package's versions; `dotnet nuget locals http-cache --clear`
clears it. What each release changed, and what an app upgrading to it does, is its
[changelog](https://github.com/rkingon/Levee/blob/main/CHANGELOG.md).

What the app is made of beyond a project per role is a flag each:

| Flag | |
|---|---|
| `--surface http\|mcp\|both` | The catalog at `/ops`, as MCP tools at `/mcp` for the platform's own agents (`Levee.Mcp`), or both. `http` by default. |
| `--no-jobs` | No Oxbow: no queue worked, no `Levee.Oxbow`, the pipeline test's Postgres without Oxbow's tables. |
| `--composition` | A Composition project: the registration every Host shares (`Add<Name>(services, configuration)`), the access policy in it. Without one, the Host is the root. |
| `--tool` | A Tool project: the owner's work for a database, every deploy: its migrations, Oxbow's tables, the roles the Hosts connect as, the modules and the grants, then any search's fill ([the Tool, whole](postgres.md#the-tool-whole)). |
| `--sign-in` | Sign-in: people signing in through the Host (Levee.Identity), by an emailed code, its store set up by the Tool, which it adds. Its delivery and admission are stubs that refuse until the app writes them ([From the scaffold](sign-in.md#from-the-scaffold)). |
| `--emails` | The app's emails as Razor components, with [Mailboat](https://github.com/rkingon/mailboat): `src/<Name>.Emails`, written as `dotnet levee generate emails` writes it, each email held to a snapshot by a unit test ([An email's templates](providers.md#an-emails-templates)). |
| `--web NAME` | A web, `src/<Name>.<NAME>`, written as `dotnet levee generate web` writes one; once per web (`--web Site --web Admin`). The first also writes `src/<Name>.Web`, what the webs share, and the app's pnpm workspace (`pnpm-workspace.yaml`, and `package.json` pinning pnpm, at its root), which each web joins. A web needs Node.js 20.19 or 22.12 and later, and pnpm (or corepack), to run, not to build; where they're there, `new` installs its packages before it builds, so the build holds its scripts to the rules. |
| `--output DIR` | Where, if not `./<Name>`: a new directory, or one in use, as a repository just made with its README, `.gitignore` and `nuget.config` is. Its `.gitignore` and `.gitattributes` gain the app's lines, its `nuget.config` the app's source and its tool manifest (`dotnet-tools.json` at the root, as `dotnet new tool-manifest` writes it, or in `.config`) the app's tools, beside its own; any other file the app writes that's already there, or another solution, is named and refused before anything is written. |
| `--package-source SOURCE` | A feed beside nuget.org (a local one, as trials use), written to the app's `nuget.config`. |
| `--no-build` | Write the app only; `dotnet tool restore && dotnet build` later. A restore or build that fails leaves the app in place and names the command to rerun. |
| `--ask`, `--defaults` | On a terminal, `new` with no name asks each choice, naming its flag, then prints the command that says it all; `--ask` asks though the name was given. It never asks without a terminal (an agent, CI), or with `--defaults`. |

## One command to a signed-in page

With Docker running, an app made with a web (`--web Portal`) is one command from a page. Made with `--sign-in` too (and
an HTTP surface: an `mcp`-only app's webs are public), its web signs in through the Host's own pages once the app has written the stubs `new` leaves
([From the scaffold](sign-in.md#from-the-scaffold)); what follows is the scaffold without it:

```sh
dotnet levee dev
```

It builds the app, starts a Postgres for it in Docker (the checkout's own, `levee-acme-billing-dev-<checkout>`, kept between runs), sets that database up
as its owner would, then runs the Host and each web under `dotnet watch`, the Host connected as the app's role. Open the
web it lists, sign in at its `/sign-in` (a path of the web's own, named in its `Program.cs`) with any subject (Development's stand-in for the app's identity provider,
asking for the claim the scaffold's Host reads, the app's to change), and its pages send operations as that person: a
member of the tenants their memberships name, which the app grants ([A subject in many scopes](security.md#a-subject-in-many-scopes)),
its first from the Tool as the owner or by a person founding their own. Nothing needs configuring first: a Host with no
`Postgres:Host` gets the development database, one that has its own keeps it, and outside Development a Host
with none refuses to start, saying which setting to set ([Postgres](postgres.md#in-development)).

The scaffold ships its first migration, `migrationBuilder.AddLeveeSchema()` alone, so that first `dev` applies it as
production's owner does, with `dotnet ef` pinned in the app's tool manifest and the design-time factory it makes the
context from beside the context. Each table after is a migration `dotnet ef migrations add` writes, with its policy
([Migrations](postgres.md#migrations)); the next `dotnet levee dev` applies it over the database it made, keeping what's
in it.

## The CLI

Inside the app, in order, each line as written:

<!-- runs: quickstart -->
```sh
dotnet levee brief                                # what an agent reads before designing: every need by name, and what to write for it
dotnet levee brief --need a-live-screen           # a need's entry: each shape for it, and the section to read before writing it
dotnet levee docs jobs#steps                      # a page, or one section, as markdown: the depth a need's entry names
dotnet test                                       # the scaffold's tests: its unit project's, and its pipeline project's on Postgres in Docker
dotnet levee generate operation notes.create CreateNote --access member --summary "Writes a note." \
    --scoped-by Tenant --writes --idempotency conflicts --result NoteView --errors notes.too_long
dotnet levee catalog                              # builds the Host and lists what it serves (--json)
dotnet levee catalog --write                      # publishes it: catalog.json beside the Host, committed with the code
dotnet levee diff                                 # the build's catalog against catalog.json: fails on what it doesn't record
dotnet levee check                                # every LEVEE rule the app breaks or suppresses, by rule and project (--json)
dotnet levee explain LEVEE004                     # a rule's why, the shape it refuses, the shape to write
```

What `generate operation` writes is a start: its test sends the contract as it was generated, so a member added to the
record is added to its test too, since `dotnet levee dev` and `dotnet test` build the test projects with the rest.

The database's SQL, printed for its owner to run; none of these connects to a database:

<!-- runs: quickstart -->
```sh
dotnet levee db schema --jobs                     # the owner's DDL: Levee's functions and audit, Oxbow's tables
dotnet levee db isolate notes tenant_id
dotnet levee db share plans                       # a table every scope reads, only platform operations write
dotnet levee db child team_members team_id teams id tenant_id   # a child table held to its root's scope
dotnet levee db grants app_role --jobs-role jobs_role   # the runtime role's grants, enqueuing alone; the jobs role's
```

An app with a Tool (`--tool`) runs all of it as the owner instead, every deploy: `dotnet run --project
src/Acme.Billing.Tool`, given the server and the owner's login (`Postgres:Host`, `Postgres:Logins:owner`) and the logins
the Hosts connect as, makes the roles and grants them after the migrations ([the Tool, whole](postgres.md#the-tool-whole)).

`app_role` and `jobs_role` are two logins the owner creates first, neither a superuser nor bypassing row-level
security, owning nothing: the Host connects as the first (`Postgres:Logins:app`), and Oxbow works the queue as
the second (`Postgres:Logins:jobs`), a credential only a process that works queues holds
([the jobs role](jobs.md#the-jobs-role)), both over verified TLS ([TLS to Postgres](postgres.md#tls-to-postgres)). In development `dotnet levee dev` runs all of this for you, as `app` and
`jobs`; these are for the database the app deploys to.

When you need them:

- **A sibling app,** by the tool this one pins, written, restored and built: `dotnet levee new Acme.Ops --output ../Acme.Ops`.
- **A vendor's adapter** starts from the port it implements, declared first in Application
  ([Vendor calls](providers.md#you-write)); then `dotnet levee generate adapter AcmeRates --port IShippingRates --transport http --acts reads`
  previews it, and `--write` writes it.
- **Emails** people read: `dotnet levee generate emails` writes a project of them as Razor components, a first one and its
  snapshot test ([An email's templates](providers.md#an-emails-templates)).
- **A web** (a site, an admin): `dotnet levee generate web Site` writes one, reaching the platform only through its typed
  client, with its Vite project, its pages and their tests (`--public` for a site no one signs in to); then
  `dotnet levee dev` runs every Host and web under `dotnet watch` ([Webs](web.md)).
- **A live page** follows a subscription: `dotnet levee generate live Notes --from WatchNotes` writes the list, the stream
  pushing it as the subscription says it changed, the page and its test, in the app's web
  ([Live pages](web.md#live-pages)).

The app is its solution, the `.slnx` `new` writes: each command finds it at or above the directory it runs in and reads
the app's projects from what it lists (its Host, its Tool, its webs, its tests), so a project beside them it doesn't
list (a vendored sample, a copy of these docs' examples, a submodule) is no part of it, and `dev` never runs one.
[The CLI reference](reference/cli.md) has every command and option.

### The brief

`brief` is read from the tool's own packages, not written beside them: each shape from the `[Brief]` on the type an app
writes against. So the pinned tool prints the brief of the version the app is on, and the scaffold's `AGENTS.md` points at
it rather than copying it. A need it doesn't list has no shape in Levee yet.

It prints an index: every need on a line, its name and what to write for it, under the command printing a need's entry,
`dotnet levee brief --need <name>`, the name of a need Levee ships being its anchor on [the needs
page](reference/needs.md). An entry is every shape for the need, each with the section to read before writing it, so a
need added costs the index one line and the brief has no ceiling.

Inside an app it lists the app's own shapes beside Levee's, under the same needs: each `[Brief]` in the projects and
packages its Hosts build with (a module's operations, its Host part), marked with the project it's in, its `Doc` a file
in the app from its root, or a rule. It builds each Host first (`--no-build` reads the last build), and a Host that doesn't
build is named above the index with its fix, the rest still printed.

<!-- snippet: brief-of-the-app -->
```csharp
// What an agent working in the app reads in `dotnet levee brief`, beside Levee's shapes: the app's own shape for a need.
[Brief("Billing a tenant for what's due",
    Shape = "Send IssueDueBills(tenant) as a member, on a schedule or a button: it queues one job per due bill, each issuing it once; never issue a bill from a handler of your own.",
    Index = "`IssueDueBills` sent as a member",
    Doc = "docs/aggregates.md#A rule across rows, without a row lock")]
[Operation("bills.issue_due", "member", Summary = "Queues a job to issue each bill that's due.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record IssueDueBills(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->
Above its index it names where what every need sits in is read (the shape of an app, an operation's path, every kind of
failure, the error codes), and each entry names the section to read before writing a shape: `dotnet levee docs
<page>#<heading>` prints that section from the same tool, so an agent reads the index once and the rest a need and a
section at a time.

### Checking an app

`dotnet levee check` runs every rule over an app, project by project (compiled once without analyzers, then each
analyzed alone), so one project's errors never hide another's, except that a project failing the generator's rules
stops those that reference it from compiling until it's fixed: how a consumer sees what adopting Levee asks of it. A
project that publishes its catalog is held to it, as `diff` holds it.

A suppressed rule is listed with its reason and still fails the check: a migration may build with one, but it's green
only once none is left. A suppression builds at all only while the app declares it's migrating
(`<LeveeAllowSuppressions>true</LeveeAllowSuppressions>`). Partway through a migration, projects that don't compile yet
are named and the rest still checked. A project whose analyzed build fails on anything but a LEVEE rule (a CA rule its
`.editorconfig` makes an error) is named with its errors and its analysis is incomplete: the check isn't green until it
builds. `--json` lists each such project beside the findings, as an entry with `"incomplete": true` and no rule.

A build the tool starts that stalls is killed, and the command fails with what it said
([CLI](reference/cli.md) has each process's time).

## Packages

<!-- generated: packages -->
| Package | |
|---|---|
| `Levee` | The core: a catalog of declared operations, one pipeline, the contract wire, and the generator and analyzers that hold them. |
| `Levee.EntityFrameworkCore` | Levee's unit of work on EF Core and Postgres: one transaction per operation, read-only when declared, scoped by row-level security, audited; a [Cached] read's result kept until a write in its partition commits. |
| `Levee.Admin` | Staff's admin over what runs, a module of Levee's own: every tenant's jobs listed, inspected, retried and cancelled, and the audit read a tenant, a parent or the platform at a time, the platform's staff's alone. |
| `Levee.ApiAccess` | API access, a module of Levee's own: the API keys and OAuth clients a scope issues, held to their access words and their scope, and the leads the app's credentials are written with; referenced from the project that declares the app's context. |
| `Levee.Events` | Product events drained from the audit to a warehouse or a workflow, as a module of Levee's own: each drain an Oxbow periodic job with its own cursor, buffer and filter, its tables and its role's grants installed with the module. |
| `Levee.Identity` | Sign-in, a module of Levee's own: the platform's staff and where a supplied scheme's secret is sealed, referenced from the project that declares the app's context; its Host side, Levee.Identity.Host, is the Host's. |
| `Levee.Inbound` | A vendor's deliveries, as a module of Levee's own: its webhooks verified and kept before they're answered, its polls and held sockets, the inbox, each delivery processed as its connection and replayed; its tables and jobs installed with the module, referenced from the project that declares the app's context. |
| `Levee.Invitations` | Invitations by address, a module of Levee's own: a partition's or a parent's, accepted by the invitee's own write (Joins = Join.Invited), delivered through the app's operation. |
| `Levee.Organizations` | The platform's directory, a module of Levee's own: its staff list and found organizations and administer their members, through any client they connect. |
| `Levee.Plans` | What the platform decides for each tenant: its plan, the flags it turns on, the quota limits it allows and its settings, read in the operation's transaction and written by the platform alone. |
| `Levee.Sandbox` | A deployed sandbox: in the environment named Sandbox, providers answered by the same stand-ins and scenarios as under dotnet levee dev, every delivery captured in the sandbox's database, and nothing sent to a real vendor. |
| `Levee.Webhooks` | Outbound webhooks, a module of Levee's own: a tenant's endpoints subscribed to the catalog's events, each delivery recorded in the write's own transaction and sent after it commits, signed as Standard Webhooks. |
| `Levee.ApiAccess.Host` | API access's Host side: the scheme that reads an API key presented as a bearer token, activated by a Host's generated AddLeveeHost (o.ApiKeys()), beside the Levee.ApiAccess module the app composes. |
| `Levee.Identity.Host` | Sign-in's Host side, beside the Levee.Identity module the app composes: ASP.NET Core Identity's users and OpenIddict's server composed into the Host the same way every time, their tables a context and a role of their own, activated by a Host's generated AddLeveeHost (o.Identity(...)) and mapped by its MapLeveeHost; the Tool sets its store up with LeveeIdentitySetup. |
| `Levee.Inbound.Host` | A vendor's deliveries' Host side: the webhook route each source's deliveries are posted to, mapped by a Host's generated MapLeveeHost, each source's route in its AddLeveeHost (o.Webhook&lt;TSource>(pattern)), beside the Levee.Inbound module the app composes. |
| `Levee.Admin.Contracts` | The contracts of Levee's own administration, the platform's staff's: organizations, their members and invitations, and the credentials the platform names; every tenant's jobs, deliveries, audit and drains. |
| `Levee.AspNetCore` | Levee's catalog over HTTP: every operation at POST /ops/{name}, no logic of its own; and an app's public API, its routes answered by the dispatcher and documented as OpenAPI from the same contract. |
| `Levee.Assistant` | A signed-in person's operations as Microsoft.Extensions.AI tools, for the app's own chat assistant: each call through the ordinary pipeline as that person, held to the place the app binds. |
| `Levee.Client` | A typed client for a Levee platform's /ops: send an operation, get its Result, over HTTP, typed by a Contracts project's catalog, or a web's over every one it references. |
| `Levee.Http` | Outbound provider calls for a Levee platform's adapters: a typed client per vendor through IHttpClientFactory, each action safe to repeat by nature or by the vendor's idempotency key, so retries are Levee's, the vendor's failures as Levee's, an event per attempt, and a vendor's OAuth 2.0 client-credentials token had, kept and had again. |
| `Levee.Mcp` | Levee's catalog over MCP: a tool per operation, through the dispatcher, no logic of its own. |
| `Levee.Oxbow` | Oxbow enlisted in Levee's unit of work: every job inserted in the operation's transaction, and operations themselves as jobs. |
| `Levee.Pages` | A page Levee answers with, written as the app's own component in its own layout: LeveePage&lt;TState> given what to say, and &lt;PostForm> posting to Levee's handler; shared by Levee.Web's pages, Levee.Identity.Host's and a Host's consent, without a web's build. |
| `Levee.S3` | A product-event drain into S3, or a store that speaks its API: each batch one JSON Lines object keyed by the batch, so a retry overwrites it. |
| `Levee.Testing` | Postgres for an app's pipeline tests as production has it: Levee's schema run by the owner, the app connected as a role that owns nothing and doesn't bypass row-level security, a scope's billed vendor sends read as that role; an in-memory recorder of billed vendor sends, a fake of a vendor's wire under its provider's own pipeline, for a test of an adapter; and a web's signed-in session, for a test of what its pages send. |
| `Levee.Web` | A web's plumbing: Razor components rendered on the server, htmx with idiomorph, Vite run by dotnet watch and built by dotnet publish, a theme the server emits, live pages over a subscription, and scripts as light-DOM elements, held by rules in the build and in Vite. |
| `Levee.Cli` | dotnet levee: print an agent's brief, scaffold a Levee app, generate operations and vendors' adapters, list and publish the catalog and hold the build to it, print the database's schema and grants. |
<!-- end-generated -->

`MapLeveeOperations` (`/ops`) is the platform's own surface, for its own clients and agents, which reach it through
`Levee.Client` ([Clients, catalog & MCP](clients.md)), as a web's pages do ([Webs](web.md)). A public API, with routes,
versions and a contract outside customers rely on, is the app's to design, in a `Projection` project
([The shape of an app](shape.md#roles)).
