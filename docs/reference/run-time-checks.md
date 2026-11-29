# Run-time checks

<!-- generated from each RunTimeCheck in Levee's packages by tests/Levee.Docs.Tests: LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests rewrites it. -->

What Levee refuses as an app runs, where no check at start could see it (a call's argument, what an operation did), each
with what's wrong, then `Fix:` and the shape to write. "…" is what the check names from the app it found.

## Jobs

### No process

```text wrap
No IProcess<…> is registered to run what this starts. Fix: implement it in Application, where the generated registration finds it.
```

### Not from handler

```text wrap
… only from an operation's handler, as it runs, in its transaction: …. Fix: call it from the handler, awaited before it returns.
```

### Not repeatable

```text wrap
… can't run as a job: jobs run at least once, and it declares that repeating it isn't safe (Idempotency.None). Fix: declare what a repeat does, Idempotent (it leaves the same state) or Conflicts (it's refused), as LEVEE105 says.
```

### Secret input

```text wrap
… can't run as a job: its input … is a secret, and job inputs are stored. Fix: pass a reference to it, or seal them: AddLeveeJobs(sealSecrets: true) with Oxbow's AddArgsEncryption.
```

### Secret process input

```text wrap
… can't start a process: its input … is a secret, and a process's input is stored. Fix: pass a reference to it, or seal them: AddLeveeJobs(sealSecrets: true) with Oxbow's AddArgsEncryption.
```

### Started from read

```text wrap
… declares only reads, and starting a process is an effect. Fix: start it from an operation that declares Effects.Write.
```

### Step null

```text wrap
Step … answered null, which a step never does: its result is what every later run reads. Fix: answer a value (Unit.Value for a step that only acts).
```

### Step secret

```text wrap
Step …'s result … is a secret, and a step's result is stored. Fix: return a reference to it, or seal them: AddLeveeJobs(sealSecrets: true) with Oxbow's AddArgsEncryption.
```

### Streams

```text wrap
… streams, and a job runs an operation that answers once. Fix: enqueue an operation that does the work; the subscription reads what it wrote.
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

## Subscriptions

### From read

```text wrap
… was raised by …, which declares only reads: raising a signal is an effect. Fix: raise it from the operation that writes the change, which declares Effects.Write.
```

### Into another scope

```text wrap
… raised … into another scope: only a platform operation names one. Fix: raise it with no scope, RaiseAsync(kind, key, ct), into the operation's own.
```

### Key too long

```text wrap
A signal's key is at most 200 characters: it names what changed, not what it is. Fix: key it by the row's id, and read the row again.
```

### Kind

```text wrap
'…' isn't a signal kind. Fix: lowercase segments joined by dots, as notes.changed.
```

### Outside operation

```text wrap
… was raised outside an operation, and a signal is sent with the operation's transaction. Fix: raise it from the handler of the operation that changed what it names.
```

### Platform without scope

```text wrap
… is a platform operation raising … with no scope, which would reach every unscoped watcher and none of the scope whose rows changed. Fix: name it: RaiseAsync(kind, key, scope, ct), once for each scope it changed.
```

### Watch outside subscription

```text wrap
… is watched from a subscription's handler, which the dispatcher scopes: there's none streaming here. Fix: call WatchAsync from the ISubscriptionHandler's SubscribeAsync.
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
