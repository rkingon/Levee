# Clients, catalog & MCP

## A typed client

`MapLeveeOperations` (`/ops`) is the platform's own surface, for its own clients and agents, which reach it through
`Levee.Client`:

```csharp
services.AddLeveeClient(Acme.Billing.Contracts.LeveeCatalog.Catalog, http => http.BaseAddress = new("https://billing.internal"))
    .AddHttpMessageHandler<BillingAuth>();          // the app's authentication
var invoice = await client.SendAsync(new CreateInvoice(...), ct);   // Result<InvoiceView>, the platform's own Error on failure
```

A public API, with routes, versions and a contract outside customers rely on, is the app's to design, in a `Projection`
project.

Projections an app writes itself (typed REST routes, a webhook) answer failures through `LeveeProblems`, exactly as
`MapLeveeOperations` does.

## The published catalog

`catalog.json`, beside the Host, is the published catalog: what clients and queued jobs were built against, written one
way (ordered, indented) so a change to it reads as a diff in review. `dotnet levee diff` fails on every change the build
makes that it doesn't record, as a public API change fails until it's recorded, and names each that strands a client, a
queued job, or an answer the platform kept, with its fix: a new required input, a removed member or error code, a renamed
operation, an answer that may now be null. Recording a breaking change, in the same change, is the deliberate act; no flag passes one.
`check` holds every project that publishes a catalog to it (in `--json`, each change is an entry of rule `catalog`), and
`new` writes the scaffold's, a placeholder the app's first catalog replaces without stranding anyone. [the published catalog](clients.md#the-published-catalog) has what strands whom, and why.

The catalog is the platform's published language: what its clients are built against, and what a job queued today will
be run against tomorrow. It lives with the code, as `catalog.json` beside the Host, and a change to it is reviewed as a
diff, the way a `PublicAPI` change is.

```sh
dotnet levee catalog --write      # publishes the Host's catalog: src/Acme.Billing.Host/catalog.json
dotnet levee diff                 # the build's catalog against it: fails on every change it doesn't record
dotnet levee check                # Levee's rules, and every published catalog against its build
```

`catalog` and `diff` take a project (`dotnet levee diff src/Acme.Worker/Acme.Worker.csproj`), by default the app's one
Host, and build it unless told `--no-build`; `check` compares every project of the solution that publishes one.
`catalog --json` prints exactly what `--write` writes, and `diff --json` lists each change with its operation, whether
it's breaking, and its message. `dotnet levee new` writes the scaffold's catalog, so `check` is green on a new app and fails on
its first change until it's written. No client or job was built on that one, so a catalog exactly as any release's `new` wrote it is a
placeholder: the build's against it is one change that strands no one, however much it replaces (the scaffold's ping, its
placeholder refusal). The first catalog the app writes that isn't the scaffold's is the first published, held as every catalog after it is.

### What's in it

What a target serves is what its composition root says its catalog holds: the generator writes, on the Composition
project or on a Host that composes itself, the operations it serves (`LeveeServesAttribute`), so a Contracts project a
Host only calls (a reference to another platform's SDK) isn't its catalog's, and a Host that only calls serves nothing.
Those operations' contracts are found among the roled assemblies the target references, transitively: a project is its
build's assembly and what that references, found beside it or where its `deps.json` says restore put it, in the package
folders the project's restore resolved (its own `NuGet.Config` included, read from its assets file); an assembly is the
same, with NuGet's global folder; a directory is every assembly in it, each with what it references. A reference the
`deps.json` says restore put somewhere it isn't is an error that names it, never a catalog quietly missing it. Where
nothing in reach composes (a Contracts project's own build), the catalog is the operations its assemblies declare.

One entry per operation the Host serves, internal ones included (a job runs them by name): its name, access, effects,
idempotency, scope, summary, its input, its result, whether a write retried under its key is answered what was kept
(`replayable`: not when its result may carry a `[Secret]`, which is never kept, counted in a type from another assembly too,
even in a member that assembly hides, by what its own generator published), the codes it declares, the refusals every
operation may answer with, and every type they reach, by name. It's read from the build: the generator writes each
operation's contract into its assembly from the source (`LeveeContractAttribute`), where a reference's nullability still
is, and the CLI reads it back without running the app. It's written one way, ordered and indented, its line breaks the
writer's and a string's own (a default holding U+2028) as they are, so the same catalog is the same text.

A type is named as the wire sees it:

- a scalar: `string`, `int`, `bool`, `Guid`, `DateOnly`, `DateTimeOffset`, `Unit`, ..., and `bytes` for a `byte[]`, which
  the wire writes as a base64 string, not an array;
- `list<T>` for an array, a list or a set (the wire writes each as an array), and `map<K, V>` for a dictionary;
- a type of the app's by its full name (`Acme.Billing.Contracts.InvoiceView`; a nested one under its holder as it's
  closed, `Acme.Outer<int>.Row`; `global::Name` in the global namespace),
  described once in the entry's `types`: a record's members (each with its wire name, its type, and its `default`, the
  JSON the wire reads it as when it's left out; a member with no `default` is required) and the names it retired
  (`retired`, [below](#a-retired-name)), an enum's values, a choice's
  cases by their `$type` (each case once, each subtype once), or a value object's scalar (only ever one of the scalars
  above, never null), format and pattern;
- `?` where the wire takes null. A member and the result are held to their annotation; a list's items and a map's
  values of a reference type are always `?`, since the wire doesn't hold those (see [decisions](https://rkingon.github.io/Levee/decisions/#open)); a
  generic record's member typed by its type parameter is `?` unless the parameter is constrained `class` or `notnull`
  and the member isn't `T?`, as the wire reads it (by the parameter, not its argument); a value type is `?` when it's
  `Nullable`.

A default is a value the wire writes and reads back as itself: LEVEE104, and the start check, refuse one it can't (a
struct's zero, `= default`; null where the member takes none, `string Note = null!`; an enum value no member names; a
number that isn't finite; text with half a surrogate pair). A name is the wire's, read whatever its case, so they refuse
two an enum's members or a record's are written by: two members of one value, `Pro` and `PRO`, or a `[JsonPropertyName]`
another member already has.

An enum is its members' names and nothing else. The wire writes each by its own name camel cased, and reads one name back
whatever its case: never a number, never names joined by commas, and it writes no value its members don't name. So the
build and the start check refuse what would make it more: `[Flags]` (a set of values is a list of a plain enum),
`[JsonStringEnumMemberName]` or any other System.Text.Json attribute on the enum or a member, and an enum behind a value
object (`[ValueObject(typeof(Tier))]`; the member's type is the enum itself). Every value a caller sends or reads is one
the catalog lists.

### What strands whom

`diff` judges an operation's name, access, scope and effects by what a caller and a job call it by, and its input and
result by who writes them on one side of the deploy and reads them on the other:

| Where | Written by | Read by | How it's read |
|---|---|---|---|
| An input | a caller built on the published catalog, which may leave out a member with a default | the platform you're deploying | strictly: a member it doesn't know is refused (`UnmappedMemberHandling.Disallow`) |
| An input | a job queued under the published catalog or any release before (a job outlives a release), so without a member added since with a default (only an operation a job may run: one that answers once and isn't `Idempotency.None`) | the platform you're deploying | strictly |
| A result | the platform you're deploying, every member | a client built on the published catalog | tolerantly: `LeveeClient` skips a member it doesn't know |
| A result | the published platform, every member: an answer a key kept, for a retry under the key to be answered (only a write's, answered once, whose result carries no `[Secret]`: `replayable`) | the platform you're deploying | tolerantly, as a client reads |
| A result | the published platform, every member: an answer a process's step recorded (only an operation a process may send: one that answers once, and reads or isn't `Idempotency.None`) | the platform you're deploying | tolerantly, as a client reads |

A change is breaking when any reader can't read what its writer wrote. Every reader, strict or tolerant, holds a member
without a default as required, holds a member to its nullability (`RespectRequiredConstructorParameters`,
`RespectNullableAnnotations`), refuses a value it can't name (an enum's, a choice's case), and reads names whatever their
case. A default is read only when a writer is without its member: a caller may leave it out, and an answer the platform
kept may be from before the member was added, since a key's answer or a step's outlives a release, so a kept answer is
judged as written by any release before, not just the published one. An answer written now has every member. Who reads
across the deploy follows from the operation, by the rules the platform runs by (`Queued` for what's enqueued,
`Declared` for what's kept): an internal one has no caller or client outside the build, only its jobs and what it kept;
one a job can't run (`Idempotency.None`) has no job, and no step records it, since a process sends only what may run
again; a read keeps nothing under a key, since a key's retry of it runs it again; a result that may carry a `[Secret]` is
never kept under a key; a subscription is never queued, and its items aren't kept, so its caller and its client are all.

Every difference fails `diff`, breaking or not: a change left out of `catalog.json` would hide the next one, which the file
would no longer see as a change (an optional member added unrecorded, then removed). A breaking one is named with whom it
strands and its fix; recording it with `dotnet levee catalog --write`, in the same change, is choosing to strand them, and
there's no flag that passes one otherwise.

#### Operations

| Change | Breaking | Why |
|---|---|---|
| Removed | yes | A client calls it by name, and a job queued for it runs it by name. |
| Renamed (its input's type under a new name) | yes | The same: what's stranded is the old name. |
| Added | no | |
| Now internal | yes | No client can call it. |
| No longer internal | no | |
| Now streams, or no longer does | yes | A client sends the one and opens the other. |
| Access changed | yes | The access policy decides by it: a caller it allowed may be refused, and so may a job one queued, authorized again as it runs. |
| Scope changed | yes | Whose rows a call sees, and where a queued job runs, move with it. |
| A repeat less safe: from reads to a write, a write gaining `External`, or idempotency moving down (safe, idempotent, conflicts, none) | yes | A client retried it, and a job repeats it, by the promise it made. |
| A repeat as safe, or safer | no | |
| A declared error code removed | yes | A client that branches on it never takes that branch again, and the failure it named comes back as another. |
| An error code declared | no | A client reads a code it doesn't know by its kind. |
| A refusal (`[Refuses]`) removed | yes | As an error code, for every operation: told once. |
| A refusal added | no | |
| Its result may carry a `[Secret]` now (`replayable` lost) | yes | What it answered is no longer kept, so the answer the published platform kept can't be read again: a write retried under its key is refused `idempotency.replayed`, where it was answered. |
| Its result carries no `[Secret]` now | no | A retry under its key is answered what was kept. |
| A write that's a read now (and answers once still) | yes | A read's key is ignored, so what was kept under a key is never read again: a retry under its key runs it again rather than answering what it did. |
| Its summary changed | no | |

#### Members, values and cases

Each row follows from the readers above, for a write answered once that clients call and a key and a step keep; a type both input and result
carry is judged from each, so a new value in an enum both carry is breaking, from its result.

| Change | In an input | In a result | Why |
|---|---|---|---|
| A member added, without a default | breaking | breaking | A caller and a job are without it; an answer kept before it is read back without it. |
| A member added, with a default | no | no | A reader without it reads its default; a client skips an answer's member it doesn't know. |
| A member removed, that had no default | breaking | breaking | A caller and a job carry it, refused once it's unknown; a client requires it, and it isn't answered. |
| A member removed, that had a default | breaking | breaking, unless its name is retired | A caller and a job carry it; a client fills in its default, and an answer kept with it skips it, but each holds it as its type, so its name taken again by another shape strands them. |
| A name retired | no | no | |
| A name no longer retired | breaking | breaking | A client or a caller built before it was retired, a job, and an answer kept with the member it retired may each still hold it, and another member may take its name now. |
| A member gains a default | no | no | No writer left it out while it had none. |
| A member loses its default | breaking | breaking | A caller that left it out, as it could, is refused; so are a job and an answer kept from before the member was added. |
| Its default changed | breaking | breaking | A caller that leaves it out is read as something else; so are a job and an answer kept from before the member was added. |
| Takes null now | no | breaking | A client refuses the null it may be answered. |
| No longer takes null | breaking | breaking | A caller or a job may hold null there, and so may an answer kept before. |
| Its type changed | breaking | breaking | A writer writes the old one. The diff holds a member to its type, so a widening (`int` to `long`) counts too. |
| Renamed only in case, a member or an enum value | no | no | Names are read whatever their case. |
| An enum value added | no | breaking | A client can't read a value it has no name for. |
| An enum value removed | breaking | breaking | A caller or a job may hold it, and so may an answer kept before. |
| A choice's case added | no | breaking | As an enum's value. |
| A choice's case removed | breaking | breaking | As an enum's value. |
| A value object for the scalar it writes, or back | no | no | Its type's name isn't on the wire. |
| A value object's format or pattern changed | breaking | breaking | Its converter holds it to them, which the diff can't see. |
| A record renamed or moved | no | no | Its name isn't on the wire. The file's text changed, so it still fails until recorded. |

With fewer readers, fewer changes strand anyone: an internal operation's result is read only from what it kept, so a
value added to it, or null taken now, strands no one, and its input only by its jobs, though a job queued before a member was added reads its default, so a default changed or lost still strands one;
an internal operation that keeps nothing (`Idempotency.None`, its result carrying a `[Secret]`) has no reader of its result
across the deploy at all; a subscription's item is read only by its client, so a member added to it without a default, or
a value removed, is safe.

An answer's new enum value or choice case is breaking because a client can't read a value it has no name for. To add one,
every client first takes a contract that has it; then the server answers with it, and the change is recorded. One removed
from an answer, or a member that no longer takes null, waits for what was kept with it to be gone: an idempotency key's
lifetime, a process's run.

A client older than alpha.4 reads answers strictly, so a member added to an answer, with a default or not, is one it
refuses. Its rollout runs in three steps: upgrade the client's Levee package, with the contracts unchanged; deploy the
server that adds the member; then deploy the clients that need it.

### A retired name

A member removed from a record leaves its name behind: a job queued with it, an answer a key or a step kept, and a client
built before it went each hold it as the type it had. Taken again by another shape, each step looks safe against the one
before (removed with a default, added again with one), but what was written before both is read as the new one: a keyed
retry answers `internal`, and a resumed process is stuck until its record is gone. So a member removed leaves its name
retired on its record, as protobuf reserves a field:

```csharp
// Was PlayerView(Guid Id, string Name, int Score = 0)
[Retired("score")]
public sealed record PlayerView(Guid Id, string Name);
```

`diff` refuses a member removed without its name retired, with the retirement as its fix, and a name no longer retired
wherever the record is read across the deploy: a client, a caller, a job or an answer kept may be from before it was
retired. LEVEE104, and the start check, refuse a member written under a retired name, read whatever its
case, by its wire name (a `[JsonPropertyName]` too). The record carries its own history: `catalog.json` lists its
retired names (`"retired": ["score"]`) because the build writes them from the record, so the file stays exactly what the
build writes, with no tombstone of its own. A retired name stays retired; a new shape is a member of its own, under a name
of its own.

It covers every record a contract carries, wherever: an input, which a job queued under it holds; a result, which a client
and an answer kept hold; a subscription's item; a record nested in any of them; and a choice's case, which is a record. A
choice's cases own the members, so LEVEE104 refuses `[Retired]` on the choice itself: the name is retired on the case's
record.

A record only a process keeps, its input or a step's recorded result, is held as it's declared and no further. LEVEE115
refuses a member under a name it retires, but the catalog doesn't publish what a process keeps (see
[What it can't see](#what-it-cant-see)), so a retirement dropped there, and the name taken again, is a change nothing
compares: a process started before both resumes reading the old member as the new. Keep its retirements as an operation's
are kept; holding them across releases is [open](https://rkingon.github.io/Levee/decisions/#open).

An input's member removed is breaking either way, since a caller and a job carry it and the platform reads them strictly.
Retiring it doesn't make the platform skip it, which would lose a value sent with it unseen; it keeps the name from coming
back once nothing is left that carries it.

### What it can't see

The wire's shape, not what's done with it. A record's constructor or a value object's converter that refuses more than it
did, a handler that behaves differently, an `[OperationMetadata]` attribute, and Levee's own error codes (which come with
Levee's version) aren't in the catalog. Neither is a process's input: a queued process is found by its input's type, not
an operation's name.

## MCP

`Levee.Mcp` projects the catalog as MCP tools, for the platform's own agents. Like `/ops`, it's an internal surface: a
public MCP server whose tool names outside clients rely on is a `Projection`, the app's own.

```csharp
services.AddMcpServer()
    .WithHttpTransport()                       // or stdio
    .WithLeveeOperations(o =>
    {
        o.Principal = request => Principals.Of(request.User);
        o.Include = d => d.Get<AgentTool>() is not null;
    });
```

- **One tool per operation a client may call:** not internal, answering once. Its name is the operation's with each dot
  an underscore (`notes.create` is `notes_create`); two operations that would share a name, or one over 64 characters,
  fail at startup.
- **From the contract:** the description is the operation's summary, the input schema is its input's (`[Secret]` members
  write-only), and the hints say whether it only reads, is safe to repeat, may overwrite or remove (anything that writes:
  the contract doesn't say a write only adds), and reaches outside the platform.
- **Through the dispatcher's client path,** as the principal `Principal` resolves: authorized, scoped, audited, and never
  an internal operation. A failure answers as a tool error holding the same problem body HTTP sends.

### Options

- **`BoundInputs` and `Bind`:** inputs the server supplies rather than the model (a turn's id). They're taken out of every
  schema, matched in any casing; anything the model sends for them, in any casing, is dropped; `Bind` must supply each, or the call fails.
- **`Render`:** a result as content other than its JSON, such as an image the model should see.
- **`Send` and `Catalog`:** an MCP server with no dispatcher of its own, beside the client (stdio), sending each call to
  the app's `/ops` over the wire, with the Contracts project's `LeveeCatalog` as its catalog.

<!-- guide: pending -->
