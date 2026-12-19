# Writing Levee's docs

For whoever writes a page: the shape a guide takes, where its code comes from, and which pages nobody writes by hand.
This file isn't on the site.

## Where a page goes

`docs/sidebar.json` is the site: its sections, the pages in each (`docs/<slug>.md` at `/<slug>/`), the pages the site
generates (the rules, the decisions) and what moved (`moved`): a page that's gone redirects to the one that took its
place, and a heading that moved, on a page gone or still there, goes on to where it is now. A page not listed isn't
published; a listed one that doesn't exist fails the build. Every heading a release published must still land somewhere:
when a heading moves or goes, map it in `moved`, or `npm test` fails. The sidebar, `llms.txt` and `dotnet levee docs` all follow it.

- **Start:** why Levee, the quickstart, the shape of an app.
- **Guides:** one per opinionated area, each in the template below.
- **Reference:** generated from code, never edited (below), and the benchmarks.
- **Decisions:** generated from `docs/decisions/`, the principles they're made against, and the roadmap.

`[Brief(Doc = "docs/jobs.md#Scheduled work")]` names a page and heading the same way; a test fails when it names one
that isn't there.

## The guide template

Levee is opinionated on purpose, so every guide says the opinion first and the hook last. A guide is these sections, in
this order, enforced by `site/scripts/docs.test.mjs`:

```markdown
# <Area>

## Levee decides

The opinion, and why, in 2-3 sentences: one paragraph.

## You write

The shape, as compiled snippets: <!-- snippet: name --> (at least one).

## <Any sections of the guide's own>

Between "You write" and "What holds it": the details, the cases, the cost, coming from elsewhere.

## What holds it

What refuses the wrong shape: the rules (LEVEE004, linked by id), the startup checks, what the database guarantees.

## Your choice

The hook where the app decides (IAccessPolicy, IAdmission, a setting), or "None, on purpose." and why.

## Not here

Each held or declined decision about the area, linked: - [the request](decisions/<file>.md): what to write instead.
Or "None yet."
```

A guide being written is marked on a line of its own: `<!-- guide: stub -->`, under its title, has the five sections,
any of them "To be written", and the site shows it as a stub; `<!-- guide: pending -->`, at its end so it moves no line
an agent's `head` reads, is content moved in before the template, exempt until it's rewritten (the test fails once it
follows the template, so the marker goes). A page without a marker is held
to all of it.

## A need's section

The brief's every need names a guide's heading (a `[Brief]`'s `Doc`), and that heading is the need's alone: an agent
fetching the need reads it to write the shape, and a person reviewing what the agent wrote reads it to know what's
already held. Its own text, before any heading under it, shows the shape compiled (a snippet of `docs/Examples` outside
`Wrong/`; for a command's need, a `sh` block running it) and ends with one paragraph for the reviewer:

```markdown
**Held:** what refuses the wrong shape (the rules by id, the start's checks, what Postgres refuses). **You decide:**
what's the app's (its hook, its setting, its names), or nothing, and why.
```

Held says only what a rule, a check or the database holds, never what the shape merely suggests. `GuidesTests` (in
`Levee.Cli.Tests`) fails a need with no guide heading, a heading two needs share, and a section whose own text lacks
its compiled shape or either half of the paragraph.

## Code on a page is compiled

A page's C# is a named region of `docs/Examples`, a project per role built in the solution with Levee's analyzers and
warnings as errors, so code the build would refuse can't be shown as right. A web's Razor and TypeScript are too, in
`Examples.Web` (`@* begin-snippet: name *@` in Razor, `// begin-snippet: name` in TypeScript, whose Vite build
`Levee.Web.Tests` runs), each fenced in its language:

```csharp
// begin-snippet: operation-handler
internal sealed class CreateNoteHandler(INotes notes) : IOperationHandler<CreateNote, NoteView> { ... }
// end-snippet
```

A page names it on a line of its own: `<!-- snippet: operation-handler -->`. `npm run snippets` (in `site/`) writes a
copy beneath it, up to `<!-- end-snippet -->`, so the page reads whole on GitHub and in `dotnet levee explain`;
`npm test` fails on a copy that isn't the source's, and the site's build always reads the source. A page naming a
snippet that doesn't exist fails both. A snippet may hold others (a method whole, and a step of it a page shows apart),
and its copy leaves their markers out.

A wrong shape is a file of its own in `docs/Examples/Wrong/`, outside every project, opening with the rule it breaks
and the role it's in:

```csharp
// fires: LEVEE004
// role: Adapter
```

`SnippetTests` (in `Levee.Analyzers.Tests`) compiles it in that role and fails unless exactly that rule is raised,
inside its snippet, against the references of its role's example project: the lines the page shows are the lines the
build refuses, and nothing else. A shape wrong only beside another Contracts project (a web referencing a module's) adds a
third line, `// beside: <Its.Assembly.Name>`, and is compiled with one of a single public operation. A wrong-shape file has exactly one snippet. A wrong shape no rule can judge (where an invariant
lives, a lock where an aggregate would hold the rule) opens `// fires: nothing`: `SnippetTests` holds it to compiling
clean in its role, nullable on and every warning an error as the solution builds, so the page shows code that runs, and
the page says why it's wrong. Code that isn't C# an app compiles (a shell
session, SQL, an `.editorconfig`) stays a plain fenced block; C# in a written guide, a start page or the README that
isn't a snippet fails `npm test`, and so does a snippet in a file no project of the solution builds.

## A rule's message

A message is the instructions an agent pastes from: what's wrong, then `Fix:` and the conventional shape, as code it can
write in its own app. So the Fix names what the diagnostic knows, the developer's own: the report site hands the message
the type, member, fragment and its route, element, tag, action or operation it found (`TicketView`, `TicketList.For(Team)`,
`this.on(document, 'keydown', onKey)`), and a Vite rule's `args` the same.

What it can't know is a placeholder, in one form: angle brackets around a name beginning `Your`, cased as what goes there
(`<YourFragment>`, `<YourRouteValues>`, `<your-tag>`, `<your-route>`, `<yourClient>`). It doesn't compile, so nothing
pasted with one in it builds by accident. Inside a generic's own brackets it's the name alone,
`ConsentRefused<YourConsentRefusedPage>()`, which compiles once the app declares that type, never brackets doubled
([the decision](decisions/a-placeholder-inside-a-generics-brackets.md)). A Fix never shows a name from Levee's docs (`ProductList`, `NoteView`, `Team`)
and never writes `...` or `…` for code: both build in the docs' app and nowhere else. A type's own parameter, as the API
declares it (`Fragment<TData>`, `IAdapters<TPort>`), names the API, not code to paste.

A Fix must fit the code it fixes, not just compile: pasted, it does what the code meant. Where the diagnostic knows
enough to choose (the fragment's method, the element a request is on, whether a listener is in an element), the Fix shows
the one shape that fits, never a list with the wrong one first; a choice the code can't settle is said as when each
applies. Its code declares what it uses where it's pasted (`this.signal` in an element, `import { htmx } from 'levee'`),
or is a placeholder. A secondary pattern (a library's own call, what's enhancing rather than rendering) is the rule's
section in `docs/rules.md`, not the message's.

`MessageTests` holds every Fix to this, the descriptors' and those a report site writes into a hole, and pastes the Fix a
real diagnostic shows for a set of rules back into the code to show it builds clean, and, for LEVEE035, renders the
pasted component to show it sends the request its fragment answers; `checks.test.js` does the same for the Vite rules,
type-checking what it pasted against the runtime's types with `tsc`.

## Generated pages

Each is rendered from the code it describes by `tests/Levee.Docs.Tests`, which fails when the committed page differs;
`LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests` rewrites them. Change the code, never the page.

| Page | From |
|---|---|
| `docs/reference/rule-messages.md`, each rule page's "The build says" | `src/Levee.Analyzers/Descriptors.cs`; a rule's title there is its heading in `docs/rules.md` |
| `docs/reference/needs.md` | each `[Brief]` in the packages and the tool |
| `docs/reference/cli.md` | `Cli.Commands` in `src/Levee.Cli/Cli.cs`, which `help` prints too |
| `docs/reference/roles.md` | `Roles.Allowed` and `Roles.Holds` in `src/Levee.Analyzers/Roles.cs` |
| `docs/reference/errors.md` | `LeveeErrors`: each code's `[LeveeCode(kind)]` and its `<summary>` |
| `docs/reference/startup-checks.md` | each `StartupCheck` field: a refusal at start is declared once and raised with `.Format(...)` |
| `docs/reference/run-time-checks.md` | each `RunTimeCheck` field: a refusal no check at start could make (a call's argument, what an operation did), declared and raised the same way |
| `docs/reference/options.md` | each public `*Options` type in `src/`, read from its source |
| `docs/reference/api.md` | each package's `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt`, with the summaries of its XML docs |
| `docs/reference/architecture.md` | `docs/Examples`' build, as `dotnet levee diagram` draws it (`src/Levee.Cli/Diagram`); the solution's build first |
| The module tables in `docs/modules.md` and `docs/module-capabilities.md` | each module package's `[assembly: LeveeModule]`, the `[assembly: LeveeModuleHost]` naming it and its Host side's public `Add…`/`Map…`, between `<!-- generated: modules -->` and `<!-- end-generated -->` |
| The package tables in `README.md` and `docs/quickstart.md` | each packable csproj's `<Description>`, between `<!-- generated: packages -->` and `<!-- end-generated -->` |
| `Levee.slnx` | every project in the repository git doesn't ignore, in the folder its path names |
| The test steps in `.github/workflows/test.yml` | each test project's `<LeveeTestLane>`, between `# generated: tests <job>` and `# end-generated` |
| `src/<Package>/InternalsReached.txt`, per module and Host side | what its source binds of the internals its friends let it see, read from its compile as `src/Directory.Build.targets` records it under `obj/`; the solution's build first |

The packages are listed in one order everywhere, derived from what each declares: core (`Levee`, and
`Levee.EntityFrameworkCore`, where a module's schema is defined), the modules (`[assembly: LeveeModule]`), their Host sides
(`[assembly: LeveeModuleHost]`, named `<Module>.Host`), the other libraries, then the tool (`<PackAsTool>`); by name in
each.

The rules' long form (`docs/rules.md`) is written by hand, as `dotnet levee explain` prints it; the decisions' index and
"Why doesn't Levee…?" are generated by the site from `docs/decisions/`.

### A project added

A new project touches only its own folder: its csproj, and for a package `<IsPackable>`, `<Description>` and both
`PublicAPI.*.txt` files, for a test project `<LeveeTestLane>` (`Build`, `Integration`, `Cli` or `Web`, the CI job that
runs it; `None` for a harness run as its own program; an `Integration` or `Cli` class or method its shards don't name
runs in `the rest`, and `Inventory.IntegrationShards` or `Inventory.CliShards` moves one between them). Then `LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests` puts it in the
solution, the package tables, the API page and CI; the CLI's brief and the Docs tests' references find a package
themselves. Where two branches each add one, a conflict in a generated list is resolved by regenerating: `Levee.slnx`
from either side, a page or the workflow with its hand-written parts merged first.

## A decision

One file per decision in `docs/decisions/`, named for it:

```markdown
---
status: held
release: next
from: app-a
---

# The request or question, as asked

What Levee does: the answer, one short paragraph.

**Why:** the reason.
```

`status` is `built`, `held` (Levee keeps its shape; the consumer changes its side), `declined` (not Levee's to hold) or
`open`. `from` is neutral: `app-a`, `app-b`, `app-c`, `apps`, `a consumer`, `a trial`, `an audit`, `the maintainer` or
`a fork`; never a trial's scenario or its words. `supersedes: <file>` names a decision this one replaced, and the one it
replaced keeps its status and opens with what replaced it: `Superseded by [<the successor>](<file>.md)`, or, where some of
it still holds, `Partly superseded by [<the successor>](<file>.md): <what still holds>` (`DecisionsTests` refuses one that
doesn't); the tool and the site name the successor beside it. A guide's "Not here" links its area's held and declined
decisions. `release` is `next` until the release that ships it, which stamps its version there.

## A change's notes

Each change adds its own file, `dotnet keybump add <slug> --bump <bump>` (after `dotnet tool restore`, once per clone),
rather than editing `CHANGELOG.md`; a release merges them ([RELEASING.md](../RELEASING.md)). It's written as the release
will read: a `## Upgrading` for what an app has to do, a `## <Package>` for each package it changes
(`dotnet keybump packages` lists them), `## Levee.Analyzers`, `## Docs` or `## Repository`, each a list led in bold:

```markdown
---
bump: major
---

## Upgrading
- **A send whose sealed credential doesn't open answers `provider.credential_unreadable`**, where it answered `internal`.

## Levee.Http
- **`ProviderCredential.Basic(sealed, c => c.Username, c => c.Password)`:** HTTP Basic (RFC 7617), encoded as it's sent.
```

`bump` is `major` for a change an app has to act on, `minor` for something new, `patch` for a fix; before 1.0 a major
moves the version as a minor does, and 1.0.0 comes only when it's named. Links are relative to `CHANGELOG.md`, and
`dotnet keybump check` fails one that leads nowhere. A follow-up to a change not yet released edits its file.
`git config core.hooksPath .githooks`, once per clone, refuses a push without one, as CI does.
