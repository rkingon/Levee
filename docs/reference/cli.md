# CLI

<!-- generated from the tool's command table, src/Levee.Cli/Cli.cs by tests/Levee.Docs.Tests: LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests rewrites it. -->

`dotnet levee`, installed into the app's tool manifest and pinned, so every agent in the repo runs the same rules
([Quickstart](../quickstart.md)). `dotnet levee help` prints the same.

The app is its solution: the nearest directory at or above where a command runs that holds one, its `.slnx` (else its
`.sln`; two of a kind are refused), and the app's projects are the ones it lists, read for their `LeveeRole`. A project
it doesn't list (a vendored sample, a copy of the docs' examples, a submodule, a `tools/` Host) is no part of the app,
wherever it sits: no command runs it or reads its sources.

Every process the tool starts runs within a time: 15 minutes for each restore or build, 2 minutes for
each evaluation. One that doesn't finish is killed with everything it started, and the command fails naming it and
everything it said. The limits are each process's, not the command's: `new`, `catalog`, `diff` and `generate adapter`
build, `check` builds the app once, then each project, and `dev` builds it once. `dev`'s watches are the exception:
they run until it's stopped; so is the Tool `dev tool` runs, until it exits.

## brief

```sh
dotnet levee brief [HOST] [--no-build] [--need NAME]...
```

What an agent reads before it designs anything, this version's, from the tool itself: where to read what every need sits in, the command printing a need's entry, then an index of every need an app meets, a line each, its name and what to write for it. --need prints a need's entry, by the name its row begins with (or the need as written; once per need), every shape for it with the section to read before writing it. Inside an app, the app's own shapes beside Levee's, under the same needs: each [Brief] in the projects and packages its Hosts build with (each Host the solution lists, or the one named), built first unless --no-build; a Host that doesn't build is named with its fix, and the rest still printed.

## docs

```sh
dotnet levee docs [PAGE[#HEADING]]...
```

Every guide and reference page, as markdown, from the tool itself: with no page, each page and its sections; a page whole, or one section and what's under it, by its heading or anchor, read as a link in a page names it (jobs.md#steps). The API page (docs api) is every public signature.

## new

```sh
dotnet levee new <Name> [--surface http|mcp|both] [--no-jobs] [--composition] [--tool] [--web NAME]... [--output DIR]
                       [--package-source SOURCE] [--no-build] [--ask | --defaults]
```

An app with a project per role, wired to Levee, its tool pinned at the version that ran, restored and built: HTTP, MCP or both, with or without jobs, a Composition project, a Tool project, and a web for each --web, each written as generate web writes it (as --public, with no sign-in, when the Host serves no HTTP). Its Host maps /health/live and /health/ready, for the orchestrator's probes. On a terminal, a missing name (or --ask) asks each choice, naming its flag, and prints the command that says it all; it never asks without one, or with --defaults.

## generate web

```sh
dotnet levee generate web <Name> [--public]
```

A web of the app, src/&lt;App>.&lt;Name>: a process serving pages that reaches the platform only through Levee.Client (its catalog, and a DelegatingHandler forwarding the token the caller's sign-in saved, when they signed in, Development's sign-in at the web's /sign-in until the app's own, its fields (sub and tenant) the claims the Host's Authentication reads; --public, none, for a site with no sign-in), Levee.Web, its Vite project with an element, a page sending health.ping, a form answering a 422, and a test of its pages against a stubbed platform; a live page is generate live's. The first web also writes src/&lt;App>.Web, what the app's webs share: the theme, the handler forwarding credentials, the page-wide elements, and elements more than one web shows. Each web's ui/ joins the app's pnpm workspace (pnpm-workspace.yaml and package.json at its root, pinning pnpm), one install and one pnpm-lock.yaml for every web. Refuses a name that's taken, writing nothing.

## generate live

```sh
dotnet levee generate live <Page> --from SUBSCRIPTION [--web NAME] [--list OPERATION]
```

A live page in a web (the app's one, or --web's) following a subscription Contracts declares, its positional members the page's route (string, Guid, int or long): a list fragment, &lt;Page>List (Fragment&lt;IReadOnlyList&lt;TItem>>, each item's members shown plainly), loading the list operation that takes what the subscription takes (an IOperation&lt;IReadOnlyList&lt;TItem>>; --list names one, and none is refused with the command that writes it); the page's stream, &lt;Page>Live, opening the subscription through LeveeClient as the page's caller and pushing the list rendered again on each change (LiveEvent.Push: a burst one push, what it opens with skipped), mapped in Program.cs; the page, the list its first paint rendered with the page by &lt;HxRegion Push=... Rendered="true" />, morphing each push in, inside &lt;HxLive> opening the stream; and a test in the app's tests of the first paint and a push, against the stubbed platform. Refuses a page, component or class name that's taken, writing nothing.

## generate action

```sh
dotnet levee generate action <Name> --on PAGE --operation OPERATION [--set MEMBER=VALUE]... [--confirm QUESTION] [--web NAME]
```

A button on each row of a live page generate live wrote, sending one operation as the page's caller: a post fragment, &lt;Name> (Fragment&lt;TResult>), its input filled from the page's route, the row (each member the row has by name, and the version the reader saw, the row's Version, into the member ExpectedVersion reads, however the operation declares it: an IVersionedOperation's, or one named ExpectedVersion) and each --set (an enum, a bool, a number, text or a Guid every row's button sends), or left to its default; answering the list read again, as the page's stream pushes it, so the two agree; a stale version (store.stale) answered as that list with the row as it is now and why nothing was done, and a refusal as that list and the platform's message, each 422. The &lt;HxButton> (--confirm asks first) goes at the end of each row of &lt;Page>List, its URL the row's, so each push renders it as the row is now; and a test in the app's tests of the send, the push and a stale version, against the stubbed platform, whose StubPlatform now refuses (Refuse(operation, error)) and keeps each input (Inputs). Refuses a member it can't fill, a row value no URL carries, a versioned operation whose row has no Version of its type, a --set of the version, and a name that's taken, each with its Fix, writing nothing.

## generate form

```sh
dotnet levee generate form <Name> --operation OPERATION [--on PAGE] [--set MEMBER=VALUE]... [--web NAME]
```

A form in a web (the app's one, or --web's) sending one operation Contracts declares, as the page's caller: a post fragment, &lt;Name> (Fragment&lt;TResult>), and its form, &lt;Name>Form (an HxForm), a field per member the reader types (text; a number, a date or a time by its input's type; a bool a checkbox; an enum a select; a value object that parses text; a Guid Id the form's own, hidden, fresh each time and kept across a 422), each named by the key the platform reads that member by; the members the page's route carries (its scope among them) and each --set (an enum, a bool, a number, text or a Guid) aren't fields, and one with a default no field takes is left to it. A field that doesn't read as its type, and what the platform refuses (a validation failure, by the key it names a member by: as its handler names it, or $.member), answers the form again, 422, what was typed kept, each error beside its field (aria-invalid, aria-describedby, so &lt;levee-focus> moves to the first), what names no field above it. Done, it raises &lt;Name>Events.Sent, an HxEvent&lt;&lt;Name>Sent> carrying what was sent, which an element listens for, and a toast, and answers the form fresh. --on places it on a page: after an existing page's heading, or on a new page whose route carries the operation's scope. A test in the app's tests: a valid submit sends the operation and raises the event, a refused one answers 422 beside its field with what was typed kept, and each key the platform refuses a member by marks its field. Refuses an operation held to a version (a row's action sends one), a member it can't fill, the operation's scope where no route carries it, and a name that's taken, each with its Fix, writing nothing.

## generate operation

```sh
dotnet levee generate operation <name> <Type> --access A --summary S (--scoped-by PROPERTY | --parent-by PROPERTY | --caller-scoped | --unscoped | --platform)
                                [--writes --idempotency idempotent|conflicts|none] [--result TYPE] [--errors CODE,...] [--subscription]
```

The contract, its handler and a catalog test, in the app's Contracts, Application and PipelineTest projects. --result names what it answers: a type (NoteView), a scalar's keyword (int, string?) or a generic of them (IReadOnlyList&lt;NoteView>), each the app hasn't declared written as a record, and one Levee has (Unit, SignInAs) never. --parent-by writes an operation at the parent's level (Level = ScopeLevel.Parent), its input naming the parent (IParentScopedOperation, an organization above its projects); a write there changes the parent's memberships and invitations alone (LEVEE124). --subscription writes a subscription instead (ISubscription&lt;TYPE>, --result its item), its handler watching, reading, then following, as the subscriptions guide shows.

## generate adapter

```sh
dotnet levee generate adapter <Vendor> --port IPORT --transport http --acts reads|idempotently|bykey|once [--billed] [--write]
                              [--project ADAPTERS] [--tests TESTS] [--no-build]
```

A vendor's adapter of a port, read from its build: the typed client, the adapter, its setup and selection, and a test over a fake of the vendor's wire. An action that acts is tested inside AdapterOperation.Enter(), bykey and once keyed on the send id the port marks [SendId]. Previews the diff until --write; never overwrites.

## catalog

```sh
dotnet levee catalog [PROJECT | ASSEMBLY | DIRECTORY] [--no-build] [--json | --write]
```

Every operation a Host (by default, the app's one Host) can see, read from its build. --json prints the catalog as it's published; --write publishes it, to catalog.json beside the project, naming each change it records over the one there that strands a client or a queued job, as diff would.

## catalog merge

```sh
dotnet levee catalog merge <BASE> <OURS> <THEIRS> [PATH [MARKER-SIZE]]
```

git's merge driver for catalog.json (%O %A %B %P %L), saying what it found on standard error: merges it entry by entry (an operation, an event, a process, what's tested of each, the refusals every operation shares), each side's change to an entry the other left as it was kept, written over OURS as catalog --write writes it. An entry both sides changed differently, or a type the base described once that the merge would describe two ways, is named and left unmerged as git merges its lines (exit 1, markers where the lines conflict); a file that isn't a catalog Levee writes is merged by lines alone, as git would without the driver (exit 129 where git merge-file itself fails). Set up once per clone, beside a line per published catalog in .gitattributes (src/&lt;App>.Host/catalog.json merge=levee-catalog, which dotnet levee new writes): git config merge.levee-catalog.driver "dotnet levee catalog merge %O %A %B %P %L".

## diff

```sh
dotnet levee diff [PROJECT] [--no-build] [--json]
```

The project's build (by default, the app's one Host) against the catalog.json beside it: fails on every change it doesn't record, naming each that strands a client or a queued job, with its fix.

## dev

```sh
dotnet levee dev [NAME...] [--port NAME=PORT]... [--no-build] [--no-database | --reset-database]
```

Every Host and web of the app (each a project its solution lists; or those named, as Site or Acme.Billing.Site) under dotnet watch, after one build of the solution, a line per project as it's built, each watch started once the one before it has built (each builds what its project references first, so two started at once would build what they share together): each line prefixed with its project, each web's host running its own Vite on a port it picks, Ctrl+C stopping them all with everything they started. Each that listens (a web, or a Host on Microsoft.NET.Sdk.Web whose LeveeDevListens isn't false) does on its own port: --port's, else the URLs its launchSettings.json's applicationUrl names, https as given beside its http (`http://127.0.0.1:0`, as the scaffold writes it, names none), else the one it had last time (remembered in the app's .levee/dev-ports.json) while it's free, else a free one from 5100 up, said as it's chosen; a port named on purpose that's taken refuses the run, saying what holds it, and a remembered one moves, saying so; a Host that doesn't listen gets no port. Each web is given the URL of the one Host that listens as its Levee:Platform (the variable Levee__Platform: none dev sets is named as an MSBuild property, which every variable a build runs with is), and, where that Host references Levee.Identity (a package or a project, as MSBuild evaluates its references), as its Identity:Authority too (Identity__Authority), the provider's issuer being the URL it's reached at; each Host, and the Tool, every web's URL as Levee:Webs:&lt;Web>, by the name dev lists it by (Levee__Webs__Site), and every Host's that listens, its own too, as Levee:Hosts:&lt;Host> (Levee__Hosts__Api), one not run this time having the URL dev last gave it (kept beside its port, in .levee/dev-urls.json), else the first its launchSettings.json's applicationUrl pins, unless dev has given that port to something else (a process, another project, the database), and none where it has neither (two that listen whose names differ only in case are refused, since a setting's key ignores case); and once every process is up (one that listens once it has, a Host that doesn't once its host logs Application started.), dev lists where, a Host that doesn't listen as running (no HTTP). Each runs in Development where nothing it inherits or its launch profile says otherwise: where neither ASPNETCORE_ENVIRONMENT nor DOTNET_ENVIRONMENT is set for one that listens, dev sets ASPNETCORE_ENVIRONMENT; where DOTNET_ENVIRONMENT, all a generic host reads, is unset for a Host that doesn't, dev sets it, to the ASPNETCORE_ENVIRONMENT given, else Development. A process that fails before it's up is reported at once, its last lines together: one whose app exited or whose build failed under its watch, which the watch starts again on the save that fixes it, while the rest go on; or one whose watch ended, which stops them all. Node.js is checked first when a web runs, and a web's packages missing are installed once, at the app's root (its pnpm workspace; pnpm, or corepack, to install them). A Host it runs in Development (every value set for its environment saying so) with no Postgres:Host of its own is given a database: a Postgres in Docker of the checkout's own (levee-&lt;app>-dev-&lt;checkout>, a hash of the app root's real path, so two checkouts of one app never share one), on the image the Hosts evaluate as LeveeDevPostgresImage (postgres:17-alpine where none does; a pgvector image for an app that needs it), its data in a volume of that name, recording the image, kept between runs on a port remembered beside the others (from 5433 up; a port another checkout's Postgres takes first moves it on); each labeled with the app, the checkout and this machine, and refused where a container or volume of its name doesn't say it's this checkout's; a volume another image wrote refused, with --reset-database as the fix; made as production's owner makes one, every run (the app's role and the jobs role the Hosts name as Postgres:Logins:app:Username and Postgres:Logins:jobs:Username, app and jobs where none does, Levee's schema and Oxbow's tables unless the app's migrations make them, the app's migrations by its Tool, else by dotnet ef, as the owner, then the grants, unless its Tool grants them), each step safe to run again; and given the Postgres settings LeveeDataSource.Create reads (the server, SslMode Disable, and the logins app and, with jobs, jobs), as those roles; its Tool, the owner's and the same logins, run from its own directory, so its own appsettings.Development.json is read, each line it writes shown (dev tool runs it the same way, by hand). Hosts that name different roles refuse the run, as does a kept database granted to others (--reset-database starts it afresh). A table no policy holds is named, with the commands that print its policy. Docker not running fails the run with its fix; a database a Host names is its own, and a run that would give some Hosts dev's database while others name their own is refused, with its fix; a migration naming a role dev doesn't make is told which it makes; --no-database provisions none; --reset-database removes the checkout's container and its volume first. The app-wide database dev made before a checkout had its own (levee-&lt;app>-dev) is named, with how to retire it, never used or removed. Its watches run until it's stopped.

## dev tool

```sh
dotnet levee dev tool [-- ARG...]
```

The app's Tool, run as dev runs it: against the database dev made for the checkout it's run in (levee-&lt;app>-dev-&lt;checkout>), as its owner (postgres, password levee) with the logins dev gives the Hosts, each web's URL as Levee:Webs:&lt;Web> and each listening Host's as Levee:Hosts:&lt;Host> (the URL dev last gave it, else its launchSettings.json's, as dev gives one it doesn't run), in Development, from its own directory, where its appsettings.json and appsettings.Development.json are read, built first; each ARG after -- is passed to it as given (dotnet levee dev tool -- &lt;your-verb> &lt;your-arg>). What it writes is shown as it writes it, and its exit code is the command's. Refuses an app whose solution lists no Tool or several, and a database dev hasn't made, set up or granted to the roles the Hosts name, with the fix: dotnet levee dev first.

## dev down

```sh
dotnet levee dev down
```

Stops the Postgres dev made for the checkout it's run in, its data kept: dotnet levee dev starts it again. Nothing else's: a container of its name dev didn't make for this checkout on this machine is refused.

## dev prune

```sh
dotnet levee dev prune
```

Removes the containers and volumes dev made for the app's checkouts that are gone (a worktree deleted: its directory confirmed not there; one that can't be read is kept), on this machine alone, each read whole by its labels (the app, the checkout, the machine) and never by its name; a checkout that's still there keeps its own, stopped or running, and so does this one. The app-wide database dev made before a checkout had its own (levee-&lt;app>-dev) is named with how to retire it, never removed: a checkout on an earlier Levee still uses it.

## token

```sh
dotnet levee token <NAME=VALUE>...
```

A Development token carrying each claim, in order, the first who signed in, as a web's Development sign-in makes one: send it as Authorization: Bearer &lt;token> from curl, an MCP client or anything else with no web to sign in through, and the Host's AddLeveeDevelopment() makes each a claim of its name, its principal made by the delegate production's token goes through (dotnet levee token sub=ada). Unsigned, so honored only in Development; a test makes one with Levee.Testing's LeveeDevelopmentToken.For.

## check

```sh
dotnet levee check [DIRECTORY] [--json]
```

Every LEVEE rule the app breaks or suppresses, project by project: compiles everything once without the analyzers, then analyzes each project alone, so one project's errors never hide another's, though a project failing the generator's rules stops those that reference it from compiling. A project that publishes catalog.json is held to it, as diff holds it. Green only with no finding, no suppression (each still fails it), no catalog change unrecorded or left uncompared, and every project compiled and analyzed in full: one that doesn't compile, or whose analyzed build fails on anything but a LEVEE rule, is named as incomplete (--json: an entry with "incomplete": true and no rule). Its builds go to bin/levee-check and obj/levee-check, so it runs beside dev's watches, which build into bin and obj.

## explain

```sh
dotnet levee explain [LEVEEnnn]
```

A rule's why, the shape it refuses and the shape to write instead; every rule, without an id.

## db schema

```sh
dotnet levee db schema [--jobs] [--schema S]
```

The owner's DDL: Levee's functions and audit (and Oxbow's tables, held to who enqueues).

## db leads

```sh
dotnet levee db leads [--schema S]
```

The app's credential leads, as the one new CredentialLeads { ... } its sources declare, each lead a literal: written by the owner after the DDL and on every change of them, since a Host whose leads aren't the database's doesn't start. Refused where the app declares none, several, or one it can't read whole.

## db jobs-guard

```sh
dotnet levee db jobs-guard [--schema S]
```

What holds Oxbow's queue to who enqueues, for an install from before 0.0.1-alpha.5.

## db roles

```sh
dotnet levee db roles <role> [--jobs-role JOBS]
```

The app's login roles, made or held to what Levee's grants accept, and PUBLIC's defaults revoked, each grant as the role that made it: run before the grants, every deploy, by a role that makes roles, the owner or a managed database's master; a master that isn't the owner of public is granted it to set role to (grant &lt;owner> to &lt;master> with inherit false, set true), and what PUBLIC still holds after is refused, naming who granted it.

## db isolate

```sh
dotnet levee db isolate <table> <column> [--partition [--read-only] | --parent] [--schema S]
```

A table's row-level security policy: one scope's rows, with --partition every scope of one partition's (the key's part before its first ':'), with --read-only as well read by the partition and written by the platform alone, or with --parent a parent's rows, read by every partition under it and written by the platform alone.

## db parents

```sh
dotnet levee db parents <table> <partition-column> <parent-column> [--schema S]
```

Names the table where each partition's parent is (a project's organization), after its own --parent or share policy: Levee keeps a mapping in step with it, and moving a partition is an update of its row.

## db share

```sh
dotnet levee db share <table> [--schema S]
```

A table every scope reads and only platform operations write.

## db platform

```sh
dotnet levee db platform <table> [--schema S]
```

A table only platform operations read and write.

## db child

```sh
dotnet levee db child <table> <key> <root> <root-key> <column> [--schema S]
```

A child table held to its root's scope.

## db grants

```sh
dotnet levee db grants <role> [--jobs-role JOBS] [--schema S]
```

What the app's runtime role needs (and, with jobs, enqueuing alone; the jobs role, Oxbow's worker).

## db drain

```sh
dotnet levee db drain <role> [--schema S]
```

What the product-event drains' own role needs: the audit, every scope's, their cursors, and the replay of what they rejected.

## db replay

```sh
dotnet levee db replay <drain> [--event ID]... [--schema S]
```

The events a drain rejected for good (levee_event_rejected), every one or each --event, asked for again: run by the owner, the drain's next run delivers each as it was kept, to the drain as it is now.

## version

```sh
dotnet levee version
```

The tool's version; --version prints it too.
