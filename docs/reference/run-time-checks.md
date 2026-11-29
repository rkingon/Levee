# Run-time checks

<!-- generated from each RunTimeCheck in Levee's packages by tests/Levee.Docs.Tests: LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests rewrites it. -->

What Levee refuses as an app runs, where no check at start could see it (the database as a process's first operation
finds it, a call's argument, what an operation did), each with what's wrong, then `Fix:` and the shape to write. "…" is what the check names from the app it found.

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

## Jobs

### Secret unsealed

```text wrap
…, sent in step …, answers …, a secret, and a step's write is kept to answer its rerun, but this process's results aren't sealed. Fix: answer a reference to the secret, not the secret; or seal them: AddLeveeJobs(sealSecrets: true) with Oxbow's AddArgsEncryption.
```

### Sent twice

```text wrap
Step … sent … twice with the same input in one run: a step's write is kept under a key made of what it is, so the second would only be answered as the first, not done again. Fix: make each send's input name what it's for (carry the item's id, the line it's about), or send the repeat from a step of its own.
```

## Operations & the pipeline

### Check sends effects

```text wrap
…, which declares …, was sent from …: a check has no effects, and the call it checks is retried as what that call declares. Fix: send … from the handler of an operation that declares ….
```

### Process sends unrepeatable

```text wrap
… sent …, which declares that repeating it isn't safe (…): a process runs at least once, from the top after a failure or a snooze, so it would send … again, and what it did committed on its own. Fix: declare … Idempotent (a repeat leaves the same state) or Conflicts (a repeat is refused), as a job's operation is.
```

### Sends beyond its effects

```text wrap
… sends …, which declares …, and … doesn't: what an operation sends is what it does, and …'s callers retry it as what it declares. Fix: declare … on …, or send … from an operation that does.
```

### Sends less repeatable

```text wrap
… may be run again and …, which it sends, may not (…): a repeat of … would send … again, and what it did committed on its own. Fix: declare … no safer to repeat than …, or make … as safe to repeat as ….
```

### Sent after it ended

```text wrap
… was sent from …: it acts for no call, so nothing holds what it sends to anyone's contract. Fix: send it from the handler, awaited before the handler returns; work that runs after an operation is a job it enqueues (IJobs).
```

## Postgres

### Child not shared

```text wrap
…, where …'s … are kept, isn't held by the policies … is, so a … that loads could load only some of its …. Fix: share it as … is (ShareAcrossScopes("…")).
```

### Child policies

```text wrap
…, where …'s … are kept, isn't held by the policies … is, so a … that loads could load only some of its …. Fix: give … its own copy of …'s scope column, isolated as … is (EnableScopeIsolation("…", "…")), and a key to the root over its id and scope (HoldChildToRoot("…", "…", "…", "…", "…"), LeveeSchema.ChildOf), with … setting a …'s scope as it adds one.
```

### Child unkeyed

```text wrap
…, where …'s … are kept, has no validated key to …, over columns that can't be null, of …'s id and its scope (…), so a … of another scope could sit under a …, and a … would load without it. Fix: give … its own copy of …'s scope column, isolated as … is (EnableScopeIsolation("…", "…")), and a key to the root over its id and scope (HoldChildToRoot("…", "…", "…", "…", "…"), LeveeSchema.ChildOf), with … setting a …'s scope as it adds one.
```

### Not an identifier

```text wrap
"…" isn't a Postgres identifier Levee writes unquoted, as the …. Fix: name it in lowercase letters, digits and underscores, starting with a letter or an underscore, at most 63 characters (app_role, billing).
```

### Outside an operation

```text wrap
The app's DbContext ran a command outside an operation's unit of work (…), so it's not authorized, scoped or audited. Fix: send an operation through the Dispatcher; a Tool's owner work runs inside LeveeOwner.Run().
```

### Oxbow unregistered

```text wrap
Oxbow's tables are installed but the app doesn't register Oxbow, which is what answers for them, so its role reaches a queue no one holds: …. Fix: register it in the Host, services.AddLeveeOxbow() (Levee.Oxbow), or drop Oxbow's tables if the app runs no jobs; never isolate or share them.
```

### Role unbound

```text wrap
Row-level security doesn't bind the role the app connects as: …, so every tenant's operations could see every row. Fix: connect as a role that is no superuser, doesn't bypass row-level security and owns nothing, granted only LeveeSchema.Grants(role); the owner (or a superuser) runs migrations and grants, never the app.
```

### Step keys not installed

```text wrap
A process's step sent a write, and the schema … can't keep its key until the process's job completes: it lacks levee_idempotency_complete(text, text, text, text), which 0.0.1-alpha.5 adds. Fix: run LeveeSchema.Upgrade as the owner (migrationBuilder.UpgradeLeveeSchema()), then Levee's grants again.
```

### Unprotected

```text wrap
Row-level security doesn't hold what the app's role can read and write, so every tenant's operations would see all of it: …. Fix: in the migration that creates a table, EnableScopeIsolation(table, column) for one scope's rows, or ShareAcrossScopes(table) for rows every scope reads and only platform operations write; create a view with (security_invoker = true); read a materialized view's data through a table instead.
```

### Unquotable

```text wrap
"…" isn't a … name Levee can write: letters, digits and underscores, or schema.table for a table. Fix: pass the name as the model maps it, unquoted, its case kept (EnableScopeIsolation("Invoices", "TenantId") for EF's defaults, EnableScopeIsolation("billing.invoices", "tenant_id") for snake_case).
```

## Product events

### No cursor

```text wrap
The drain … has no cursor row in levee_event_cursor, though its run placed one: something removed it. Fix: leave the drains' cursors to their runs; to rewind one, update its row as the owner, never delete it.
```

### Not registered here

```text wrap
No drain named … is registered here: a job for it was enqueued by a process that registers it. Fix: register every drain in the composition every process shares (AddLeveeEvents).
```

### Tracked no event

```text wrap
… tracked a …, which isn't a product event, so nothing names it or redacts it. Fix: declare it a [ProductEvent] record in Contracts, its members in the contract language: [ProductEvent] public sealed record …(...).
```

### Unplaceable

```text wrap
The drain … filters by type, and … is neither an operation in the catalog nor an event the app declares (renamed or removed), so its filter can't place it: recorded in levee_event_rejected and counted, never left out unseen. Fix: keep the operation's name, or the event's [ProductEvent("...")] name, while its records may still be drained; to deliver it, send it again from levee_event_rejected.
```

## Subscriptions

### Platform without scope

```text wrap
… is a platform operation raising … with no scope, which would reach every unscoped watcher and none of the scope whose rows changed. Fix: name it: RaiseAsync(kind, key, scope, ct), once for each scope it changed.
```

## Testing

### Jobs without tables

```text wrap
Jobs is set, but Oxbow's tables aren't there after Migrate. Fix: leave JobsSchema on, or install them in the app's migrations (OxbowSchema.GetMigrations).
```

## Vendor calls

### Acts outside external

```text wrap
… … changes the vendor's state (Acts.…), and …: what an operation does outside the platform is declared in the catalog. Fix: send it from the handler of an operation declared [Operation(..., Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]; or, if it changes nothing at the vendor (a lookup, a quote), declare it [ProviderAction(..., Acts.Reads)].
```

### Key header set by hand

```text wrap
… … sends its key in …, and was sent with that header set by WithHeader: a key has one value, the one it's held to. Fix: send the key WithIdempotencyKey(...) alone.
```

### Key missing

```text wrap
… … is held to its key, and was sent with none: every send of it (a retry, a job's, a run after a crash) would be a new act at the vendor. Fix: send it WithIdempotencyKey(sendId), the send id taken from what the operation was asked (its job's input), the same on every run.
```

### Key unexpected

```text wrap
… … acts …, and was sent with an idempotency key, which it has no header for. Fix: if the vendor holds it to the key, declare it [ProviderAction(..., Acts.ByKey)]; otherwise send no key.
```
