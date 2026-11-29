# Run-time checks

<!-- generated from each RunTimeCheck in Levee's packages by tests/Levee.Docs.Tests: LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests rewrites it. -->

What Levee refuses as an app runs, where no check at start could see it (a call's argument, what an operation did), each
with what's wrong, then `Fix:` and the shape to write. "…" is what the check names from the app it found.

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

### Step keys not installed

```text wrap
A process's step sent a write, and the schema … can't keep its key until the process's job completes: it lacks levee_idempotency_complete(text, text, text, text), which 0.0.1-alpha.5 adds. Fix: run LeveeSchema.Upgrade as the owner (migrationBuilder.UpgradeLeveeSchema()), then Levee's grants again.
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
