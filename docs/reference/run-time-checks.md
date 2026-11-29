# Run-time checks

<!-- generated from each RunTimeCheck in Levee's packages by tests/Levee.Docs.Tests: LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests rewrites it. -->

What Levee refuses as an app runs, where no check at start could see it (a call's argument, what an operation did), each
with what's wrong, then `Fix:` and the shape to write. "…" is what the check names from the app it found.

## Aggregates

### History of a composite key

```text wrap
A … is one part of …'s composite key (…), which one id can't name, so its history isn't kept. Fix: key … by one id, a typed id in Kernel over a Guid (public readonly record struct …Id(Guid Value), its key mapped with HasConversion(id => id.Value, value => new …Id(value))), the rest of its key kept as values on its row.
```

### History of no root

```text wrap
No aggregate root in … is keyed by a …, so there's no history to read by one. Fix: read it by the type of the root's key, a typed id in Kernel over a Guid (public readonly record struct InvoiceId(Guid Value), its key mapped with HasConversion(id => id.Value, value => new InvoiceId(value))) when it has one: history.OfAsync(invoice.Id, ct).
```

### History of several roots

```text wrap
A … keys … in …, so whose history to read can't be told. Fix: key each root by an id of its own type, a typed id in Kernel over a Guid (public readonly record struct …Id(Guid Value), its key mapped with HasConversion(id => id.Value, value => new …Id(value))), and read it by that.
```

### History unnamed

```text wrap
… is keyed by a … stored as …, not a uuid or an integer, so its changes aren't named in the audit and its history isn't kept. Fix: key it by a typed id in Kernel over a Guid (public readonly record struct …Id(Guid Value), its key mapped with HasConversion(id => id.Value, value => new …Id(value))), minted by context.NewId(), and read it by that.
```

## Postgres

### Not an identifier

```text wrap
"…" isn't a Postgres identifier Levee writes unquoted, as the …. Fix: name it in lowercase letters, digits and underscores, starting with a letter or an underscore, at most 63 characters (app_role, billing).
```

### Outside an operation

```text wrap
The app's DbContext ran a command outside an operation's unit of work (…), so it's not authorized, scoped or audited. Fix: send an operation through the Dispatcher; a Tool's owner work runs inside LeveeOwner.Run().
```

### Unquotable

```text wrap
"…" isn't a … name Levee can write: letters, digits and underscores, or schema.table for a table. Fix: pass the name as the model maps it, unquoted, its case kept (EnableScopeIsolation("Invoices", "TenantId") for EF's defaults, EnableScopeIsolation("billing.invoices", "tenant_id") for snake_case).
```

## Subscriptions

### Platform without scope

```text wrap
… is a platform operation raising … with no scope, which would reach every unscoped watcher and none of the scope whose rows changed. Fix: name it: RaiseAsync(kind, key, scope, ct), once for each scope it changed.
```
