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
dotnet levee new <Name> [--surface http|mcp|both] [--no-jobs] [--composition] [--tool] [--api-access] [--sign-in] [--emails] [--web NAME]...
                       [--output DIR] [--package-source SOURCE] [--no-build] [--ask | --defaults]
```

An app with a project per role, wired to Levee, its tool pinned at the version that ran, restored and built: HTTP, MCP or both, with or without jobs, a Composition project, a Tool project, API access (Levee.ApiAccess: its credential leads declared and written by the Tool after the modules; it implies --tool), sign-in (Levee.Identity: the Host signing people in by an emailed code, its store set up and each web registered as a client by the Tool, the pipeline fixture making its role; the code's delivery and who signs into which web two stubs that refuse until the app writes them; it implies --tool), the app's emails as Razor components (--emails, as generate emails writes them), and a web for each --web, each written as generate web writes it (as --public, with no sign-in, when the Host serves no HTTP). Its Host maps /health/live and /health/ready, for the orchestrator's probes. On a terminal, a missing name (or --ask) asks each choice, naming its flag, and prints the command that says it all; it never asks without one, or with --defaults.

## generate web

```sh
dotnet levee generate web <Name> [--public]
```

A web of the app, src/&lt;App>.&lt;Name>: a process serving pages that reaches the platform only through Levee.Client (its catalog, and a DelegatingHandler forwarding the token the caller's sign-in saved, when they signed in, Development's sign-in at the web's /sign-in until the app's own, its fields (sub and tenant) the claims the Host's Authentication reads; where the Host serves sign-in (Levee.Identity.Host), the Host's sign-in in every environment, and where the app's Tool registers its webs from Identity:Webs (as new --sign-in writes it), the web's Development client there and in the web's own settings; --public, none, for a site with no sign-in), Levee.Web, its Vite project with an element, a page sending health.ping, a form answering a 422, and a test of its pages against a stubbed platform; a live page is generate live's. The first web also writes src/&lt;App>.Web, what the app's webs share: the theme, the handler forwarding credentials, the page-wide elements, and elements more than one web shows. Each web's ui/ joins the app's pnpm workspace (pnpm-workspace.yaml and package.json at its root, pinning pnpm), one install and one pnpm-lock.yaml for every web. Refuses a name that's taken, writing nothing.

## generate live

```sh
dotnet levee generate live <Page> --from SUBSCRIPTION [--web NAME] [--list OPERATION]
```

A live page in a web (the app's one, or --web's) following a subscription Contracts declares, its positional members the page's route (string, Guid, int or long): a list fragment, &lt;Page>List (Fragment&lt;IReadOnlyList&lt;TItem>>, each item's members shown plainly), loading the list operation that takes what the subscription takes (an IOperation&lt;IReadOnlyList&lt;TItem>>; --list names one, and none is refused with the command that writes it); the page's stream, &lt;Page>Live, opening the subscription through LeveeClient as the page's caller and pushing the list rendered again on each change (LiveEvent.Push: a burst one push, what it opens with skipped), mapped in Program.cs; the page, the list its first paint rendered with the page by &lt;HxRegion Push=... Rendered="true" />, morphing each push in, inside &lt;HxLive> opening the stream; and a test in the app's tests of the first paint and a push, against the stubbed platform. Refuses a page, component or class name that's taken, writing nothing.

## generate action

```sh
dotnet levee generate action <Name> --on PAGE --operation OPERATION [--set MEMBER=VALUE]... [--confirm QUESTION] [--web NAME]
```

A button on each row of a live page generate live wrote, sending one operation (--operation by its type or as the catalog spells it) as the page's caller: a post fragment, &lt;Name> (Fragment&lt;TResult>), its input filled from the page's route, the row (each member the row has by name, and the version the reader saw, the row's Version, into the member ExpectedVersion reads, however the operation declares it: an IVersionedOperation's, or one named ExpectedVersion) and each --set (an enum, a bool, a number, text or a Guid every row's button sends), or left to its default; answering the list read again, as the page's stream pushes it, so the two agree; a stale version (store.stale) answered as that list with the row as it is now and why nothing was done, and a refusal as that list and the platform's message, each 422. The &lt;HxButton> (--confirm asks first) goes at the end of each row of &lt;Page>List, its URL the row's, so each push renders it as the row is now; and a test in the app's tests of the send, the push and a stale version, against the stubbed platform, whose StubPlatform now refuses (Refuse(operation, error)) and keeps each input (Inputs). Refuses a member it can't fill, a row value no URL carries, a versioned operation whose row has no Version of its type, a --set of the version, and a name that's taken, each with its Fix, writing nothing.

## generate form

```sh
dotnet levee generate form <Name> --operation OPERATION [--on PAGE] [--set MEMBER=VALUE]... [--web NAME]
```

A form in a web (the app's one, or --web's) sending one operation Contracts declares (--operation by its type, CreateNote, or as the catalog spells it, notes.create), as the page's caller: a post fragment, &lt;Name> (Fragment&lt;TResult>), and its form, &lt;Name>Form (an HxForm), a field per member the reader types (text; a number, a date or a time by its input's type; a bool a checkbox; an enum a select; a value object that parses text; a Guid Id the form's own, hidden, fresh each time and kept across a 422), each named by the key the platform reads that member by; the members the page's route carries (its scope among them) and each --set (an enum, a bool, a number, text or a Guid) aren't fields, and one with a default no field takes is left to it. A field that doesn't read as its type, and what the platform refuses (a validation failure, by the key it names a member by: as its handler names it, or $.member), answers the form again, 422, what was typed kept, each error beside its field (aria-invalid, aria-describedby, so &lt;levee-focus> moves to the first), what names no field above it. Done, it raises &lt;Name>Events.Sent, an HxEvent&lt;&lt;Name>Sent> carrying what was sent, which an element listens for, and a toast, and answers the form fresh. --on places it on a page: after an existing page's heading, or on a new page whose route carries the operation's scope. A test in the app's tests: a valid submit sends the operation and raises the event, a refused one answers 422 beside its field with what was typed kept, and each key the platform refuses a member by marks its field. Refuses an operation held to a version (a row's action sends one), a member it can't fill, the operation's scope where no route carries it, and a name that's taken, each with its Fix, writing nothing.

## generate operation

```sh
dotnet levee generate operation <name> <Type> --access A --summary S (--scoped-by PROPERTY | --parent-by PROPERTY | --caller-scoped | --unscoped | --platform)
                                [--writes --idempotency idempotent|conflicts|none] [--result TYPE] [--errors CODE,...] [--subscription]
```

The contract, its handler and a catalog test, in the app's Contracts, Application and PipelineTest projects. --result names what it answers: a type (NoteView), a scalar's keyword (int, string?) or a generic of them (IReadOnlyList&lt;NoteView>), each the app hasn't declared written as a record, and one Levee has (Unit, SignInAs) never. --parent-by writes an operation at the parent's level (Level = ScopeLevel.Parent), its input naming the parent (IParentScopedOperation, an organization above its projects); a write there is a member's, of the parent's own rows (tables under EnableScopeParentWrites) and its memberships (LEVEE124). --subscription writes a subscription instead (ISubscription&lt;TYPE>, --result its item), its handler watching, reading, then following, as the subscriptions guide shows.

## generate adapter

```sh
dotnet levee generate adapter <Vendor> --port IPORT --transport http --acts reads|idempotently|bykey|once [--billed] [--write]
                              [--project ADAPTERS] [--tests TESTS] [--no-build]
```

A vendor's adapter of a port, read from its build: the typed client, the adapter, its setup and selection, and a test over a fake of the vendor's wire. An action that acts is tested inside AdapterOperation.Enter(), bykey and once keyed on the send id the port marks [SendId]. Previews the diff until --write; never overwrites.

## connect

```sh
dotnet levee connect <Platform> --url URL [--token-url URL] [--catalog FILE] [--access WORD]... [--operation NAME]...
                      [--sandbox] [--project ADAPTERS]
dotnet levee connect <Platform> [--check]
```

Another Levee platform's operations as a typed client in the Adapter project: a method per operation its client was granted, every type they reach, sent through Levee.Http by OAuth client credentials. Written from the catalog the platform serves that client, read with &lt;Platform>__ClientId and &lt;Platform>__ClientSecret in the environment, or from its committed catalog.json (--catalog). Run again with the name alone, it asks what it asked before and names each change; --check writes nothing, and exits 1 where the client isn't what the platform serves now.

## generate emails

```sh
dotnet levee generate emails [--project ADAPTERS] [--tests UNITTESTS]
```

The app's emails as Razor components, with Mailboat: src/&lt;App>.Emails (a layout, a stylesheet and a first email, a sign-in code where a Host serves sign-in), its renderer registered by the Adapter project, a unit test holding each email's samples to accepted snapshots, and Mailboat's packages and tool pinned. The app references Mailboat and owns every file from then on. Anything already where a file goes is named, and nothing is written.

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

## diagram

```sh
dotnet levee diagram [HOST] [--no-build] [--json | --mermaid | --c4] [--view modules|roles|operations|data]
                     [--diff BASE-REF]
```

A Host's architecture (by default, the app's one Host), read from its build as catalog reads it, nothing of the app run: its projects by role and what each references, its modules (named &lt;App>.&lt;Module>.&lt;Part>), the operations and subscriptions it serves, its ports and their adapters, the vendors its build declares, the tables its migrations make and the isolation each installs, and, where the Host was found in its solution, the clients and Tool there that don't reach it by reference. As Mermaid, a view of it (--view, modules by default: each module's projects, ports, adapters and vendors; roles: each project in its role and its references; operations: what it serves by the assembly declaring each, and the clients referencing them; data: each table, its isolation and the root a child is held to); --c4, its containers; --json, the model itself (v 1, in a fixed order, so the same build prints the same bytes). A fact the build doesn't prove is unknown, saying why, never guessed: who the access policy lets call, what a handler writes or enqueues, which adapter a setting chooses, the sign-in methods Identity is configured with; and a table's isolation after raw SQL, an app's own helper, a branch or a name computed at run time in its migrations, where a policy installed after that is only declared. --diff BASE-REF prints what changed since that git ref instead, as diagram diff prints it: the Host's project at the same path is checked out at the ref into a temporary git worktree of its own, built there with the SDK that checkout names, read, and compared with the working tree's (built unless --no-build); the checkout is removed after, whatever happens. A ref git doesn't know is refused before anything is built (a CI checkout needs its history: actions/checkout's fetch-depth: 0).

## diagram diff

```sh
dotnet levee diagram diff <BASE.json> <HEAD.json>
```

What changed between two models diagram --json wrote, as markdown for a pull request's comment, so a reviewer sees what a change does to the app before its files: each operation and subscription added, removed or changed (its access, effects, idempotency, scope, errors, events, policy), each table (its isolation, the root a child is held to, its feed, append-only), each port and its adapters, each vendor (its actions, what it uses in development), each project (its role, its references), each module's projects and each client's contracts. Only the facts that changed are listed. A fact a model doesn't know stays unknown, its reason a footnote; two unknowns are no change, whatever each says why, and a known fact compares by its value, not by the migration that last touched it. Its first line is &lt;!-- levee:diagram-diff -->, so a CI step finds the comment it posted before. A file that isn't a v 1 model, whole, is refused. Exits 0 whatever it finds: it informs a review, and diff is the catalog's gate.

## diff

```sh
dotnet levee diff [PROJECT] [--no-build] [--json]
```

The project's build (by default, the app's one Host) against the catalog.json beside it: fails on every change it doesn't record, naming each that strands a client or a queued job, with its fix.

## dev

```sh
dotnet levee dev [NAME...] [--port NAME=[https:]PORT]... [--public-url [NAME=]URL] [--no-build] [--no-database | --reset-database] [--named-origins] [--real|--off|--record PROVIDER]... [--scenario PROVIDER=NAME]...
```

Every Host and web of the app (each a project its solution lists; or those named, as Site or Acme.Billing.Site) under dotnet watch, after one build of the solution less its tests (each project whose own file sets a test's LeveeRole, unconditioned, and that MSBuild evaluates as one still, after what it imports, under the configuration and platform the solution's build gives it (the solution's configuration being the one the environment's Configuration and Platform name, else MSBuild's default, mapped to the project's own by a .sln, read from a .slnx only where it maps nothing), through .levee/dev-build.slnf, so a PipelineTest project so marked that LEVEE127 still holds to an outcome no test asserts keeps nothing from starting; one whose role is imported or conditioned, that an import after its file makes another role, whose configuration can't be read (a .slnx project with a mapping of its own, or a platform but Any CPU), or that MSBuild can't evaluate is built, and still does), a line per project as it's built, each watch started once the one before it has built (each builds what its project references first, so two started at once would build what they share together): each line prefixed with its project, each web's host running its own Vite on a port it picks, Ctrl+C stopping them all with everything they started.

Ports: each that listens (a web, or a Host on Microsoft.NET.Sdk.Web whose LeveeDevListens isn't false) does on its own port: --port's (http, or https:PORT; one of each for a project at most, in place of its launch profile's), else the URLs its launchSettings.json's applicationUrl names, https as given beside its http (`http://127.0.0.1:0`, as the scaffold writes it, names none), else the one it had last time (remembered in the app's .levee/dev-ports.json) while it's free, else a free one from 5100 up, said as it's chosen; a port named on purpose that's taken refuses the run, saying what holds it, and a remembered one moves, saying so; a Host that doesn't listen gets no port.

Settings: each web is given the URL of the one Host that listens as its Levee:Platform (the variable Levee__Platform: none dev sets is named as an MSBuild property, which every variable a build runs with is), and, where that Host references Levee.Identity.Host (a package or a project, as MSBuild evaluates its references), as its Identity:Authority too (Identity__Authority), the provider's issuer being the URL it's reached at; where that Host's Identity:Issuer pins a URL on this machine, its issuer is that on the port dev serves its scheme at (Identity__Issuer, said as it's moved; where dev serves it no such scheme, said with the fix), and each web's Identity:Authority is its issuer; each Host, and the Tool, every web's URL as Levee:Webs:&lt;Web>, by the name dev lists it by (Levee__Webs__Site), and every Host's that listens, its own too, as Levee:Hosts:&lt;Host> (Levee__Hosts__Api), one not run this time having the URL dev last gave it (kept beside its port, in .levee/dev-urls.json), else the first its launchSettings.json's applicationUrl pins, unless dev has given that port to something else (a process, another project, the database), and none where it has neither (two that listen whose names differ only in case are refused, since a setting's key ignores case); and once every process is up (one that listens once it has, a Host that doesn't once its host logs Application started.), dev lists where, a Host that doesn't listen as running (no HTTP).

Environment: each runs in Development where nothing it inherits or its launch profile says otherwise: where neither ASPNETCORE_ENVIRONMENT nor DOTNET_ENVIRONMENT is set for one that listens, dev sets ASPNETCORE_ENVIRONMENT; where DOTNET_ENVIRONMENT, all a generic host reads, is unset for a Host that doesn't, dev sets it, to the ASPNETCORE_ENVIRONMENT given, else Development. Each is read in any spelling of its name, as a host's configuration reads it (DOTNET_environment), each spelling's value one more it may run in; and a variable dev sets for a process replaces every other spelling of it the process would inherit. A launch profile's value is read as dotnet watch hands it over: each %NAME% in it expanded from what the process is started with, and an empty one, alone or beside another, an environment named nothing, never Development: such a Host is neither given the database nor handed the collector.

Failures: a process that fails before it's up is reported at once, its last lines together: one whose app exited or whose build failed under its watch, which the watch starts again on the save that fixes it, while the rest go on; or one whose watch ended, which stops them all. Node.js is checked first when a web runs, and a web's packages missing are installed once, at the app's root (its pnpm workspace; pnpm, or corepack, to install them).

Database: a Host it runs in Development (every value set for its environment saying so) naming no server of its own (Postgres:Host, or a login's own Host or Port under Postgres:Logins) is given a database: a Postgres in Docker of the checkout's own (levee-&lt;app>-dev-&lt;checkout>, a hash of the app root's real path, so two checkouts of one app never share one), on the image the Hosts evaluate as LeveeDevPostgresImage (postgres:17-alpine where none does; a pgvector image for an app that needs it), its data in a volume of that name, recording the image, kept between runs on a port remembered beside the others (from 5433 up; a port another checkout's Postgres takes first moves it on); each labeled with the app, the checkout and this machine, and refused where a container or volume of its name doesn't say it's this checkout's; a volume another image wrote refused, with --reset-database as the fix; made as production's owner makes one, every run (the app's role and the jobs role the Hosts name as Postgres:Logins:app:Username and Postgres:Logins:jobs:Username, app and jobs where none does, Levee's schema and Oxbow's tables unless the app's migrations make them, the app's migrations by its Tool, else by dotnet ef, as the owner, then the grants, unless its Tool grants them), each step safe to run again; and given the Postgres settings LeveeDataSource.Create reads (the server, SslMode Disable, and the logins app and, with jobs, jobs), as those roles; its Tool, the owner's and the same logins, run from its own directory, so its own appsettings.Development.json is read, each line it writes shown (dev tool runs it the same way, by hand). Hosts that name different roles refuse the run, as does a kept database granted to others (--reset-database starts it afresh). A table no policy holds is named, with the commands that print its policy. Docker not running fails the run with its fix; a database a Host names is its own, and a run that would give some Hosts dev's database while others name their own is refused, with its fix; a migration naming a role dev doesn't make is told which it makes; --no-database provisions none; --reset-database removes the checkout's container and its volume first. The app-wide database dev made before a checkout had its own (levee-&lt;app>-dev) is named, with how to retire it, never used or removed.

Collector: it runs the checkout's collector on 127.0.0.1 (or joins the one another dotnet levee dev of the checkout runs, of the same tool), and hands each Host it runs in Development its URL and a credential of that Host's own, which reaches only what a Host sends (LEVEE_DEV_COLLECTOR, LEVEE_DEV_TOKEN; removed from every other process it starts, and refused in a launch profile): what each call did and each captured send go there, for dev trace, inbox and ui to read; a Host handed them outside Development refuses to start.

Public URL: --public-url serves the one Host that listens and signs people in with Levee.Identity (or the one NAME names, run in Development) at a tunnel's public https URL too, for a phone: dev sets it as that Host's issuer (Identity__Issuer) and every web's authority, and hands it with the collector (LEVEE_DEV_PUBLIC_URL, refused in a launch profile); while it's served, the Host's dev provider signs in only whom dotnet levee dev signin --challenge approves, at localhost too, the Host's lines say each waiting sign-in's code, the Host refuses to start where its issuer is another, and it fetches no third party's document from this machine while it's served (ThirdPartyClients(localhost: true) or not).

Origins: --named-origins reaches each web at its own name under localhost (http://site.localhost:&lt;port>; https stays on localhost, which its development certificate names), so its cookies are its own; off, as a provider's registered redirect URIs name localhost.

Providers: each provider a Host it runs in Development declares is answered as it declares (its stand-in by default, else Sandbox, Local, Off, Drop or Real: Dev = DevUses.&lt;Way> on its [Provider]); --real PROVIDER sends it to the vendor this run, --off PROVIDER fails every action as the vendor down (the outage drill), --record PROVIDER sends it through once per request with the development credential its settings give and keeps each answer in the checkout's .levee/recordings (ignored by git; no credential kept) for its stand-in's Vendor.Recorded() to replay, --scenario PROVIDER=NAME answers it by the stand-in that scenario names; each handed to the Hosts as LEVEE_DEV_PROVIDERS (with LEVEE_DEV_RECORDINGS every run; both removed from every other process, refused in a launch profile, and refusing a Host's start outside Development), a provider no Host it starts in Development declares refusing the run.

Stopping: its watches run until it's stopped, by Ctrl+C or a SIGINT, SIGTERM or SIGHUP sent to it, each stopping everything it started. In the background (dotnet levee dev &), $! is the .NET SDK's process running the tool, which passes on SIGTERM alone: kill $!.

## dev tool

```sh
dotnet levee dev tool [-- ARG...]
```

The app's Tool, run as dev runs it: against the database dev made for the checkout it's run in (levee-&lt;app>-dev-&lt;checkout>), as its owner (postgres, password levee) with the logins dev gives the Hosts, each web's URL as Levee:Webs:&lt;Web> and each listening Host's as Levee:Hosts:&lt;Host> (the URL dev last gave it, else its launchSettings.json's, as dev gives one it doesn't run), in Development, from its own directory, where its appsettings.json and appsettings.Development.json are read, built first; each ARG after -- is passed to it as given (dotnet levee dev tool -- &lt;your-verb> &lt;your-arg>). What it writes is shown as it writes it, and its exit code is the command's. Refuses an app whose solution lists no Tool or several, and a database dev hasn't made, set up or granted to the roles the Hosts name, with the fix: dotnet levee dev first.

## dev trace

```sh
dotnet levee dev trace [--last N] [--operation NAME] [--refused] [--json] [CALL]
```

The calls each Host dotnet levee dev runs in Development made, newest first, as the checkout's collector keeps them (its last 1000), read from the dev running in the checkout: a line a call (when, its id, ok, refused or failed, how long, operation, query, job or inbound, its name, how it came and who called), a refusal's code and who refused it beneath, and a bug that was one of Levee's checks its rule and Fix. --last N the newest N (50 by default), --operation only that operation's, --refused only those that didn't end ok. CALL (an id from the list) is that call whole: each step against its start (scope, authorize, admission, handler, audit, enqueue, provider, commit, rollback), its SQL, every literal a ? (a command Levee can't strip safely, its text left out), what it enqueued, how it ended, and the attempts of the jobs it enqueued, each linked to it. A job's, a process's or an inbound delivery's attempt is a call of its own, a retry a new one. --json is the collector's records as served.

## dev inbox

```sh
dotnet levee dev inbox [--to ADDRESS] [--channel email|sms|push|webhook|other] [--last N] [--json]
dotnet levee dev inbox --code --to ADDRESS [--json]
```

The deliveries the Hosts dotnet levee dev runs captured instead of sending (each provider action marked [Delivers] whose provider isn't let through to its vendor), newest first, a line each: when, the channel, to whom, the subject, the provider and action, and the call that made it; --to and --channel keep those to a recipient or by a channel, --json the collector's records. A code-bearing one (a sign-in code, an invitation, one its capture marks so) is listed without its subject or bodies: --code --to shows the newest sent to that recipient whole, through the collector's /codes.

## dev inbound

```sh
dotnet levee dev inbound ROUTE --file PAYLOAD [--header "NAME: VALUE"]... [--host NAME] [--json]
```

Replays a vendor's webhook through a Host's own route under dotnet levee dev: ROUTE the path the vendor posts to, its connection in it (/webhooks/acme/3f2c...), PAYLOAD the body as the vendor sends it. Sent once, to the Host named by --host, else the one Host dev runs in Development that listens, after it proves it holds the credential this run handed it; the route's own routing, root and connection run as a vendor's POST would. Without --header the route signs it for its connection with each scheme Levee knows (Standard Webhooks, Stripe, GitHub, Slack, Shopify), keeping the first the source's own verifier accepts, its keys never leaving the Host; one it can't sign for (Ed25519, a scheme of the vendor's own) says so. With --header it's a fixture the vendor signed, sent with those headers as they are. Prints the status the route answered; exits 1 unless a webhook route took it with a 2xx.

## dev ui

```sh
dotnet levee dev ui [--no-browser]
```

Opens the checkout's collector in a browser, at its own origin (&lt;checkout>.collector.localhost), through a URL good once for a minute that sets its session; --no-browser prints the URL and opens nothing, for a browser of your own (an agent's).

## dev signin

```sh
dotnet levee dev signin [WEB] --as EMAIL|SUBJECT [--scheme NAME] [--tenant PARTITION] [--client ID] [--path PATH] [--no-browser]
dotnet levee dev signin --challenge CODE --as EMAIL|SUBJECT [--scheme NAME] [--tenant PARTITION] [--client ID]
```

Signs in to a web as anyone, through the dev provider each Host dotnet levee dev runs in Development stands in for its external schemes (every scheme added at start, every one the app supplies, each but those its Identity:Dev:Real names): arms the checkout's collector with who the next sign-in is (an EMAIL, its subject the email lower-cased; or a SUBJECT alone; either of a person the Host's Identity:Dev:People declares, that person, their name and claims too), held to the web's client (ID, else the Identity:ClientId dev read from how it started the web: its environment, launch profile, user secrets and settings files; with neither nothing is armed) and to a scheme or any scheme of a tenant's PARTITION where given, good once for two minutes, the latest arm replacing the one before; then opens the web's sign-in (WEB, the one dev runs when there's one; PATH, /sign-in unless the web moved it), where choosing the scheme signs in as the one armed without the dev provider's page, through the scheme's real callback and everything after it. --no-browser prints the sign-in's URL and opens nothing, for a browser of your own (an agent's). A browser already signed in goes straight back as whoever it is.

--challenge approves the one sign-in whose dev provider's page shows CODE, the only way that page answers while dotnet levee dev --public-url runs (a phone signing in through a tunnel): no web is needed and nothing is opened; that page then goes on by itself as the one named, good once for two minutes.

## dev jobs

```sh
dotnet levee dev jobs [--failed] [--stuck] [--last N] [--json]
dotnet levee dev jobs <ID> [--json]
dotnet levee dev jobs retry <ID> [--json]
```

The checkout's job queue, as the collector of the dotnet levee dev running in it reads it from the database dev made, as the jobs role (Oxbow's own reads, its container's labels and the role's grants checked first): newest first, the jobs pending, running, failed (another attempt coming) or dead (out of attempts, or ended for good), and cancelled; with --failed, the failed and dead; with --stuck, the running ones with no sign of their run (an attempt starting, a heartbeat) for two minutes, which Oxbow can't tell from one still held. Each line: its id, its state, its operation (or process, or kind; a sealed job's is encrypted), its attempts and when. With an id, that job: its attempts that failed (how each ended, what it threw by type, and Levee's own code; never a message, which stays in the Worker's log) and the call that enqueued it (dotnet levee dev trace &lt;id>). retry runs a job that isn't running again now, through Oxbow's own retry (one out of attempts gets one more; a completed one runs again, its operation answering as it recorded); a running one is refused, since Oxbow's rescuer is what takes back a stuck one. --json prints the collector's JSON.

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
dotnet levee db isolate <table> <column> [--partition [--read-only] | --parent [--members-write]] [--schema S]
```

A table's row-level security policy: one scope's rows, with --partition every scope of one partition's (the key's part before its first ':'), with --read-only as well read by the partition and written by the platform alone, or with --parent a parent's rows, read by every partition under it and written by the platform alone, with --members-write as well by a member's write at the parent's level.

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
