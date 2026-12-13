# Failures

## Levee decides

A handler returns a failure, never throws one: `Result<T>` holds a value or an `Error` (a closed `ErrorKind`, a dotted
`Code` a client branches on, a `Message` for a person). An outcome the domain expects that isn't a failure (a refusal that
must be recorded, a declined application) is part of the result type.

## You write

The codes an operation fails with are part of its contract, declared beside its input and result:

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

Its handler ([Operations](operations.md#you-write)) returns one of them as an `Error`
(`return Error.Validation("notes.too_long", ...)`), and the dispatcher rolls back everything the operation wrote: the
caller gets the error, and nothing of the write commits.

## Every kind of failure

- **Declared.** `[Operation(..., Errors = ["notes.too_long"])]` lists what the handler fails with, shown in the catalog
  beside the input and result; a literal code the handler doesn't declare fails the build (LEVEE110). Levee's own codes
  (`LeveeErrors`) come on top of every operation's. A code the build can't see (from a domain method, a helper) is
  logged when returned undeclared; tests set `RefuseUndeclaredErrors` to fail on it instead.
- **Refusals.** The access policy and admissions declare theirs (`[Refuses(...)]`, LEVEE111), listed once for every
  operation (`OperationCatalog.Refusals`, `refusals` in `GET /ops`).
- **Bugs.** A handler that throws is `internal`: the dispatcher rolls back, logs the exception once under the trace,
  tells `IOperationOutcome`, and answers nothing but the trace to quote. A subscription that throws mid-stream ends with
  `OperationFailedException` (over HTTP, a last `error` event).
- **Retries.** `Error.Transient` says whether the same call, unchanged, may succeed later; everything that retries reads
  it: a client within its key, window and budget ([Clients](clients.md#a-typed-client)), a job with Oxbow's backoff or
  after the error's `RetryAfter`, cancelled otherwise ([Jobs](jobs.md#an-operation-as-a-job)). Transient are
  `Unavailable` (the store's contention: serialization failures, deadlocks, a lock waited on past its bound; an
  unreachable database; a vendor's wait, `Error.Unavailable(code, message, retryAfter)`) and an ordinary `internal`,
  since a handler that threw may not again;
  an `internal` the same call meets every time (an aggregate loaded in part,
  [Aggregates](aggregates.md#concurrency-case-by-case)) says it isn't, so nothing retries it. A vendor's failures through
  `Levee.Http` are `provider.*` codes, transient wherever sending again may help, every action being safe to send again;
  its answer is `Unavailable` only when it names a wait, since what an action reads comes after Levee answered what's
  transient: a refusal of the caller's input is `Validation`, a refused credential `provider.credential_refused`
  (`reply.CredentialRefused`, `Forbidden`), an unexpected answer `provider.unexpected_response` (`reply.Unexpected`),
  none retried ([LEVEE023](rules.md#levee023-a-vendor-is-called-only-through-its-typed-provider-client)).
- **Fields.** `Error.Validation(code, message, fields)` names what's wrong by each field's path: `fields`, an
  `IReadOnlyDictionary<string, IReadOnlyList<string>>`, maps a path (`lines[0].quantity`) to its messages,
  `new Dictionary<string, IReadOnlyList<string>> { ["price"] = ["Write a price, as 12.50."] }`, read back as
  `Error.Fields` (null when none is named) by a client and a web's form alike. Malformed input names the field it broke
  on.
- **Over HTTP**, every failure is `application/problem+json` (RFC 9457), a bug in a policy, an admission, an input's
  validation or the host's identity lookup included: `title`, `status`, `detail`, `code`, `kind`, `transient`, `trace`
  and, for validation, `errors` by field. `Unavailable` with a wait sets `Retry-After`.

## What holds it

- **The build:** a failure code a handler's class returns is one an operation it handles declares, or Levee's own
  (LEVEE110, which sees the codes written in source); an access policy
  or admission only with those its `[Refuses]` declares (LEVEE111).
- **At run time:** a code the build can't see is logged when it's returned undeclared, and refused outright where tests
  set `RefuseUndeclaredErrors`.
- **Levee's own codes** are the same for every operation: the [error codes reference](reference/errors.md) lists each,
  with its kind, HTTP status and whether it's transient.

## Your choice

The codes, their names and messages are the app's: one stable dotted code per failure a client branches on, with what's
wrong per field in `Error.Fields`. What's a failure and what's a domain outcome (a declined application) is the app's to
model. The shape of a failure on the wire is Levee's.

## Not here

- [Error codes built at run time](decisions/one-stable-error-code-per-failure.md): one stable code per failure.
- [A shared refusal declared once](decisions/shared-refusal-declared-once.md): declared on each operation that returns it.
- [LEVEE110 following a handler's helpers](decisions/levee110-follows-no-helpers.md): `RefuseUndeclaredErrors` in tests.
