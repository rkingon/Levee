# The published catalog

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
it's breaking, and its message. `dotnet levee new` publishes the scaffold's catalog, so an app is held to it from its first
change.

## What's in it

One entry per operation the Host serves, internal ones included (a job runs them by name): its name, access, effects,
idempotency, scope, summary, the codes it declares, the refusals every operation may answer with, its input, its result,
and every type they reach, by name. It's read from the build: the generator writes each operation's contract into its
assembly from the source (`LeveeContractAttribute`), where a reference's nullability still is, and the CLI reads it back
without running the app. It's written one way, ordered and indented, so the same catalog is the same text.

A type is named as the wire sees it:

- a scalar: `string`, `int`, `bool`, `Guid`, `DateOnly`, `DateTimeOffset`, `Unit`, ..., and `bytes` for a `byte[]`, which
  the wire writes as a base64 string, not an array;
- `list<T>` for an array, a list or a set (the wire writes each as an array), and `map<K, V>` for a dictionary;
- a type of the app's by its full name (`Acme.Billing.Contracts.InvoiceView`; a nested one under its holder as it's
  closed, `Acme.Outer<int>.Row`; `global::Name` in the global namespace),
  described once in the entry's `types`: a record's members (each with its wire name, its type, and its `default`, the
  JSON the wire reads it as when it's left out; a member with no `default` is required), an enum's values, a choice's
  cases by their `$type`, or a value object's scalar, format and pattern;
- `?` where the wire takes null. A member and the result are held to their annotation; a list's items and a map's
  values of a reference type are always `?`, since the wire doesn't hold those (see [decisions](decisions.md#open)); a
  generic record's member typed by its type parameter is `?` unless the parameter is constrained `class` or `notnull`
  and the member isn't `T?`, as the wire reads it (by the parameter, not its argument); a value type is `?` when it's
  `Nullable`.

A default is a value the wire writes: LEVEE104 refuses one it can't (a struct's zero, `= default`; an enum value no member
names; a number that isn't finite), and an enum with two members of one value, which the wire writes by one name.

## What strands whom

`diff` judges each change by what the wire does to a caller built on the published catalog, and to a job queued under it:

- a caller sends every member it knows, and the platform refuses one it doesn't know (`UnmappedMemberHandling.Disallow`);
- a member without a default is required, and a member is held to its nullability (`RespectRequiredConstructorParameters`,
  `RespectNullableAnnotations`);
- a caller reads an answer tolerantly of what the platform adds: `LeveeClient` skips a member it doesn't know, but
  refuses one missing that it requires, null where it was promised a value, and a value it can't name (an enum's, a
  choice's case);
- the platform reads an answer it kept the same way: an idempotency key's replay, and a process's recorded step, read
  back after a deploy;
- names are read whatever their case;
- a job keeps its input as the wire wrote it, every member included, and runs its operation by name;
- `LeveeClient` retries a read, and a write by its declared idempotency, and a job runs at least once.

Every difference fails `diff`, breaking or not: a change left out of `catalog.json` would hide the next one, which the file
would no longer see as a change (an optional member added unrecorded, then removed). A breaking one is named with whom it
strands and its fix; recording it with `dotnet levee catalog --write`, in the same change, is choosing to strand them, and
there's no flag that passes one otherwise.

### Operations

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
| Its summary changed | no | |

### Members, values and cases

An input is what a caller sends and a job keeps; a result (or a stream's item) is what a caller reads, and what the
platform kept of it reads back. A type both carry is judged from each side: a new value in an enum both carry is
breaking, from its result.

| Change | In an input | In a result | Why |
|---|---|---|---|
| A member added, without a default | breaking | breaking | An input refuses a caller that doesn't send it; an answer kept before it (a key's replay, a process's recorded step) is read back without it. |
| A member added, with a default | no | no | A caller skips an answer's member it doesn't know, and an answer kept before it reads it as its default. |
| A member removed | breaking | breaking without a default, not with one | A caller sends every member it knows, refused once it's unknown; a caller requires an answer's member that had no default, and fills in one that did, and an answer kept with it skips it. A member renamed is one removed and one added. |
| A member gains a default | no | no | An answer writes every member. |
| A member loses its default | breaking | no | A caller that left it out, as it could, is refused. |
| Its default changed | breaking | no | A caller that leaves it out is sent as something else; an answer writes every member, so its default is never read. |
| Takes null now | no | breaking | A caller refuses null where it was promised a value. |
| No longer takes null | breaking | no | A caller that sends null is refused. |
| Its type changed | breaking | breaking | A caller sends and reads the old one. The diff holds a member to its type, so a widening (`int` to `long`) counts too. |
| Renamed only in case | no | no | Names are read whatever their case. |
| An enum value added | no | breaking | A caller skips a member it doesn't know, but can't read a value it doesn't know. |
| An enum value removed | breaking | no | A caller that sends it is refused. |
| A choice's case added | no | breaking | As an enum's value. |
| A choice's case removed | breaking | no | |
| A value object for the scalar it writes, or back | no | no | Its type's name isn't on the wire. |
| A value object's format or pattern changed | breaking | breaking | Its converter holds it to them, which the diff can't see. |
| A record renamed or moved | no | no | Its name isn't on the wire. The file's text changed, so it still fails until recorded. |

An answer's new enum value or choice case is breaking because a caller can't read a value it has no name for. To add one,
every client first takes a contract that has it; then the server answers with it, and the change is recorded.

A client older than alpha.4 reads answers strictly, so a member added to an answer, with a default or not, is one it
refuses. Its rollout runs in three steps: upgrade the client's Levee package, with the contracts unchanged; deploy the
server that adds the member; then deploy the clients that need it.

## What it can't see

The wire's shape, not what's done with it. A record's constructor or a value object's converter that refuses more than it
did, a handler that behaves differently, an `[OperationMetadata]` attribute, and Levee's own error codes (which come with
Levee's version) aren't in the catalog. Neither is a process's input: a queued process is found by its input's type, not
an operation's name.
