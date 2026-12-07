---
bump: major
---

## Upgrading
- **Run the grants again before a write cancels a job** (`LeveeJobsSchema.Grants`, or what `dotnet levee db grants
  <app_role> --jobs-role <jobs_role>` prints): they make `levee_oxbow_cancel_job` and grant it to the app's role; until
  then `IJobs.CancelAsync` is refused, saying so.
- **An implementation of `IJobs` of the app's own (a test's fake) adds `CancelAsync`.**
- **Upgrade every process that works a queue before a write cancels a job:** an earlier one can run again a job a rescue
  let go before its cancel committed.
- **A job queued before the upgrade is cancelled by the platform's write alone**, unless it's a process (cancelled from
  the scope it was started in) or an unsealed operation's job with a declared discard (from the scope that keeps): what else was
  queued then records no scope it was authorized in.

## Levee
- **`IJobs.CancelAsync(jobId, ct)`:** a job or a process cancelled by the write that makes it pointless, from that write's
  handler and committed with it: one waiting never runs (`JobCancelled.Waiting`), a running one's cancellation token is
  signalled on whichever node runs it once the write commits (`JobCancelled.Running`). Held to the jobs of the write's
  own scope, as each was authorized; another scope's answers `JobCancelled.None`
  ([guide](docs/jobs.md#a-job-cancelled-by-a-write), [decision](docs/decisions/a-running-job-cancelled-by-a-write.md)).

## Levee.Oxbow
- **A job's row keeps the scope it was authorized in** (`levee:target`): an operation scoped by its input, or the
  platform's job enqueued from a tenant's write, is where its input or its target points, not where its enqueuer was.
  A job runs only there: one whose row says otherwise is refused, not run.
- **A job a rescue let run again before its cancel committed isn't run:** it ends cancelled.

## Levee.Analyzers
- **LEVEE022 refuses SQL that calls `levee_<prefix>cancel_job`:** a job is cancelled through `IJobs.CancelAsync`, from a
  write's handler. LEVEE117 and LEVEE018 name cancelling among what a check doesn't do and what `IJobs` does.

## Docs
- [Jobs & processes](docs/jobs.md#a-job-cancelled-by-a-write) gains "A job cancelled by a write"; `docs/Examples` keeps
  a reminder's job and cancels it when the reminder is called off. [Security](docs/security.md) says what the app's role
  may cancel.
