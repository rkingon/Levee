# The shape of an app

An app on Levee is a solution of projects, each in one role, around a catalog of operations every call goes through. This
page is that shape; the guides take each part in turn.

## Roles

Every project that references Levee, or that a Levee project references, declares one, or the build fails (LEVEE001):

```xml
<LeveeRole>Application</LeveeRole>
```

[The roles reference](reference/roles.md) has what each may reference and holds, from the analyzer's role graph.

A Web serves pages, beside Client, one per surface (a site, the app, an admin), sharing plumbing through a Web project
of its own. It references Kernel, Contracts, Client and other webs (LEVEE002), packages only of ASP.NET Core,
`Levee.Client`, OpenTelemetry and pure libraries it allows by name (LEVEE008), and does no I/O (LEVEE012): what a page
shows, the platform answered, through `Levee.Client`.

A Projection is the app's own public API ([A public API](clients.md#a-public-api)): routes on ASP.NET Core, so a
library that takes the framework by reference, and Levee.AspNetCore, seeing only Kernel, Contracts and other
Projections:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <LeveeRole>Projection</LeveeRole>
  </PropertyGroup>
  <ItemGroup>
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
    <PackageReference Include="Levee.AspNetCore" />
    <ProjectReference Include="../<YourApp>.Contracts/<YourApp>.Contracts.csproj" />
  </ItemGroup>
</Project>
```

A module's pages and callbacks are a `HostPart`, which only a Host references, and maps ([A module](modules.md)).

Kernel, Contracts, Domain and Application reference nothing outside the app but the BCL,
`Microsoft.Extensions.*.Abstractions` and `Levee` (LEVEE008), or a pure package (no I/O, no framework) allowed by name or
prefix:

```xml
<LeveeAllowedReferences>NodaTime;Vogen*</LeveeAllowedReferences>
```

Configuration isn't theirs: Application takes a settings record ([below](#settings)). What its handlers share (a store
over several repositories, a calculation over ports) is an internal class they take by constructor, which the generated
registration registers, scoped: nothing registers Application's classes by hand.

## Ports and adapters

What Application needs from outside (data, a vendor, a store) is a port it declares; handlers depend on ports, and
nothing in Contracts, Domain or Application does I/O (LEVEE012). Adapters implement ports in Adapter projects and register
themselves: the generated composition binds every port, or the build fails (LEVEE107–108). What an adapter needs beyond
its ports (a provider's typed client, its options, a vendor's SDK) is an internal static `[AdapterSetup]` method of its
project, which that registration calls wherever the app composes, a Host composing itself included (LEVEE118).

<!-- snippet: port -->
```csharp
// What's needed, not where it comes from: a setting names the adapter, never inferred.
[Port(SelectedBy = "Providers:ShippingRates")]
public interface IShippingRates
{
    Task<Result<ShippingRate>> FindAsync(Zip3 area, CancellationToken ct);
}
```
<!-- end-snippet -->

Each adapter implements it, named: `[Adapter("embedded")] internal sealed class EmbeddedShippingRates : IShippingRates`,
and `[Adapter("fixed")]` another. `Providers:ShippingRates` names the one used, checked, naming each that's wrong, as a
Host starts (with `AddLeveePostgres`'s checks) and by any process but a Tool before its first operation; a Tool checks
only a port it resolves, so one reusing the app's composition needn't set what it never uses. An optional port falls back to its null object, the domain's own
"not here": `[Port(SelectedBy = "App:Mail", Default = "none")]`. A port without `SelectedBy` has one adapter; a
repository (`IRepository<T>`) is a port without the attribute, and only an aggregate root has one.

`[Port(Many = true)]` is a set every adapter serves (integrations, channels), taken as `IEnumerable<TPort>`, or, its
adapters named (`[Adapter("ecs")]`), as `IAdapters<TPort>`, giving one by name, made only when asked for (a launcher per
workbench). A set a deployment may partly go without (a vendor it has no account with) names the setting listing what it
offers, `[Port(Many = true, OfferedBy = "Texting:Offered")]` with `Texting:Offered` = `sandbox, acme` (or an array): an
adapter not listed isn't registered, named by `IAdapters<TPort>` or asked for its settings; unset offers none; a name
the set lacks refuses the Host's start. Never a dummy key for a vendor not offered, nor a setting made nullable to dodge
the start check.

An adapter serving several ports is one instance, scoped to the operation unless
`[Adapter(Lifetime = AdapterLifetime.Singleton)]` (a client a vendor's SDK wants kept). A connection of its own, even one
the container hands it (a constructor's, a minimal API handler's or an action's parameter, an injected property,
`GetService`), is outside every operation (LEVEE018): a listener that truly needs one suppresses at that line, with why.
The Host composes and drives, naming nothing of Application's or Domain's, reaching them only through the dispatcher
(LEVEE013).

An adapter calls a vendor over HTTP through a typed provider client (`Levee.Http`), each action declared by what it
does there (reads, acts idempotently, or by the vendor's idempotency key), its records mapped into the app's types, so
none of the vendor's leaves the adapter ([Vendor calls](providers.md)).

## Settings

Settings are a record marked `[Settings("Section")]`, each parameter read from `Section:Parameter`
(`Section__Parameter` in the environment), required unless nullable or defaulted, converted to its type. It's declared
where it's taken: Application for a handler, the Adapter project for an adapter, Composition for what composes there.

<!-- snippet: settings-record -->
```csharp
// The settings a handler needs, checked as the Host starts.
[Settings("Trials")]
internal sealed record TrialSettings(int Days, string? Banner = null);
```
<!-- end-snippet -->

The generated registration binds and registers it, so whatever needs it takes the record by constructor, as a port:
never `IConfiguration`, never `IOptions`.

A Host's start checks every record and port setting before anything listens, refusing with one message naming each key
unset or unconverted, in both its forms, then `Fix:` ([startup checks](reference/startup-checks.md#settings)); a Host
never started checks before its first operation, a Tool its own records as it composes and the rest as it resolves them.
A key, a token or a password is `[property: Secret]`, with no default: the record is then `partial`, so the build writes
how it prints without the secret, and a committed `appsettings*.json` setting it fails the build (LEVEE037); it comes from
the environment, the configuration's secret store, or in Development `dotnet user-secrets`. A vendor's record names its
adapter, asked for only where its port's setting chose it or its set's `OfferedBy` offers it
([Vendor calls](providers.md#you-write)). LEVEE120 holds the shape: a sealed record, one per section, each parameter one
value (text, a number, a `bool`, a `TimeSpan`, a `Guid`, an absolute `Uri`, an enum). A setting read by name outside an
`[AdapterSetup]` or what a Composition, Host or Tool composes with (its `Program`, a method taking a builder or the
service collection) fails the build (LEVEE039).

A deployment's settings are one for every tenant. What the platform decides for each tenant (its plan, its flags, its
seats) is a tenant's settings, kept in the database per partition ([Plans, flags and settings per tenant](plans.md)).

## An operation, end to end

A contract in Contracts, its handler in Application, and where the app composes, the registration the generator wrote:
[Operations & the pipeline](operations.md#you-write) has the three, and what the pipeline does with them.

## Seen whole

`dotnet levee diagram` draws the app from its Host's build, as `catalog` reads it, nothing of it run: its projects by role
and what each references, its modules, the operations and subscriptions it serves, its ports and their adapters, the
vendors its build declares with what each uses in development (its `[Provider]`'s `Dev`, else the stand-in its project
declares), the tables its migrations make and the isolation each installs, and the clients and Tool its
solution lists beside it. As Mermaid, a view (`--view modules`, `roles`, `operations` or `data`); `--c4`, its containers;
`--json`, the model itself, in a fixed order, so the same build prints the same bytes and two of them diff.

```sh
dotnet levee diagram --view data
```

What the build doesn't prove is unknown, saying why, never drawn as if it were known: who the access policy lets call an
operation, what a handler writes or enqueues, which adapter a setting chooses, the sign-in methods Identity is configured
with. A table's isolation is read from each migration's `Up` as compiled; raw SQL, a helper of the app's given the
`MigrationBuilder`, a branch or a table named at run time leaves what it could change unknown, and a policy installed after
it only declared, since what came before may have left another. Which tables there are is held the same way: one such may
have made or dropped any, so its context's count of tables is unknown, and a table made before it isn't listed unless a
call read acts on it after; one a copy of the builder could touch leaves the context with no list at all. [The examples' architecture](reference/architecture.md)
is the docs' examples, drawn.

### In a pull request

`dotnet levee diagram --diff <ref>` says what a change does to that picture, as markdown for the pull request: each
operation and subscription added, removed or changed (its access, effects, idempotency, scope, errors, policy), each table
and its isolation, each port and its adapters, each vendor and what it uses in development, each project's references,
each module's projects and each client's contracts, only the facts that changed. A reviewer reads it before the files.

```sh
dotnet levee diagram --diff origin/main
```

The Host is built at the ref in a temporary checkout of its own (a git worktree, removed after) and compared with the
working tree. What a model doesn't know stays unknown, its reason a footnote, never compared as a change while it stays
unknown; a known fact is compared by its value, not by the migration that last touched it. `dotnet levee diagram diff
<BASE.json> <HEAD.json>` compares two models `diagram --json` wrote, where the two builds are made apart.

In GitHub Actions, one job builds and compares with read access alone (the change's code runs in its build), and another,
which runs none of it, posts the result as a comment it replaces on each push. The base is where the change branched
from (`git merge-base`), so what the base branch gained since isn't read as the change taking it away. A pull request
from a fork can't be commented on with the workflow's token; its job summary has the diff.

```yaml
name: Architecture
on: pull_request
concurrency: # a push's run replaces the one before it, so an older diff never lands after a newer one
  group: architecture-${{ github.event.pull_request.number }}
  cancel-in-progress: true

jobs:
  diagram:
    runs-on: ubuntu-latest
    permissions:
      contents: read
    steps:
      - uses: actions/checkout@v4
        with:
          ref: ${{ github.event.pull_request.head.sha }}
          fetch-depth: 0 # --diff checks the base out from this history
      - uses: actions/setup-dotnet@v4
        with:
          global-json-file: global.json
      - run: dotnet tool restore
      - run: dotnet levee diagram --diff "$(git merge-base ${{ github.event.pull_request.base.sha }} HEAD)" > diagram-diff.md
      - run: |
          if [ "$(wc -c < diagram-diff.md)" -lt 1000000 ]; then cat diagram-diff.md >> "$GITHUB_STEP_SUMMARY"
          else { head -n 5 diagram-diff.md; echo "Too long for the summary: the diagram-diff artifact has it whole."; } >> "$GITHUB_STEP_SUMMARY"; fi
      - uses: actions/upload-artifact@v4
        with:
          name: diagram-diff
          path: diagram-diff.md

  comment:
    needs: diagram
    if: github.event.pull_request.head.repo.full_name == github.repository
    runs-on: ubuntu-latest
    permissions:
      pull-requests: write
    steps:
      - uses: actions/download-artifact@v4
        with:
          name: diagram-diff
      - env:
          GH_TOKEN: ${{ github.token }}
          PR: ${{ github.event.pull_request.number }}
          RUN: ${{ github.server_url }}/${{ github.repository }}/actions/runs/${{ github.run_id }}
        run: |
          # A comment holds 65,536 characters: past that, the counts and where the whole diff is.
          if [ "$(wc -c < diagram-diff.md)" -gt 65000 ]; then
            { head -n 5 diagram-diff.md; echo "Too long for a comment: [the run]($RUN) has it whole."; } > body.md
          else cp diagram-diff.md body.md; fi
          id=$(gh api "repos/$GITHUB_REPOSITORY/issues/$PR/comments" --paginate \
            --jq '.[] | select(.user.login == "github-actions[bot]" and (.body | startswith("<!-- levee:diagram-diff -->"))) | .id' | head -n 1)
          if [ -n "$id" ]; then gh api -X PATCH "repos/$GITHUB_REPOSITORY/issues/comments/$id" -F body=@body.md
          else gh pr comment "$PR" --repo "$GITHUB_REPOSITORY" --body-file body.md; fi
```
