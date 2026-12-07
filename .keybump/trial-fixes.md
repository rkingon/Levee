---
bump: minor
---

## Upgrading
- **Run `UpgradeLeveeSchema` and the grants again:** a Host whose jobs or processes declare a discard doesn't start until the installation can mark a job whose run handed an unbilled send that changes a vendor to the wire, and a Host with an inbound source until its inbox counts a later copy that took a rejected delivery's place.
- **`quota.exceeded` answers HTTP 429**, where it answered 503: still `Unavailable`, transient, with `Retry-After`. A `Levee.Client` from before reads it as `platform.unreachable`, its wait kept.
- **A Host with a vendor's wire faked (`AddLeveeVendorWire`) polls nothing on its schedule:** a test that relied on a background poll drives it (`wire.PollAsync(source, connection, ct)`), or its fixture says `PollsInBackground()` as it composes.
- **`MayHaveReached` is true after an unbilled keyed or idempotent send the run handed over**, a 4xx answer included: a discard that read `false` there now reads `true`.

## Levee
- **A delivery whose record didn't read is logged at `Warning`** (its source, event id and what didn't read, never a value), and a later copy of the same event (the vendor's retry, a poll's) takes its place and is processed afresh; `InboundDeliveryView.Reopened` counts them. The record's naming is the source's `o.Naming` ([guide](docs/inbound.md#how-a-delivery-ends), [decision](docs/decisions/a-later-copy-of-a-delivery-that-didnt-read.md)).
- **`JobDiscarded.MayHaveReached` counts unbilled sends that change a vendor** (`Acts.ByKey`, `Acts.Idempotently`, through a provider or a tenant's endpoint), marked on the job as each is handed to the wire ([guide](docs/jobs.md#a-job-that-ends-unfinished), [decision](docs/decisions/unbilled-sends-in-may-have-reached.md)).
- **`quota.exceeded` answers 429**, read back at 429 or 503 ([decision](docs/decisions/quota-exceeded-answers-429.md)).

## Levee.EntityFrameworkCore
- **`levee_job_reached` and `levee_job_end_reach`:** the mark, committed beside the run as a billed send's record is, held to its attempt and caller; swept once the job's row is gone. **`levee_inbound.reopened`.**
- **The `HoldAggregates` start check's fix** says the migration that creates the tables, after them, will do.

## Levee.Oxbow
- **Polls held in a test's Host:** no fan-out scheduled, and none queued run, while a faked wire holds them.

## Levee.Http
- **The job's mark is committed at the transport's edge**, last before the hand-off; one that can't be kept sends nothing (`store.unavailable`).

## Levee.Identity
- **Sign-in's stores log the SQL they run at `Debug`**, so the provider's sweep stays out of a Host's Information log.

## Levee.Testing
- **`VendorWire.PollAsync(source, connection, ct)`** drives one poll (`InboundPollEnd`), and **`PollsInBackground()`** keeps the schedule ([decision](docs/decisions/polls-held-in-a-host-with-a-faked-wire.md)).
- **`LeveeStandardWebhook.Delivery(path, secret, body, ...)`** takes the `whsec_` text, as the connection and `SignedWith` do.

## Levee.Cli
- **`dotnet levee dev` makes the drains' role** in an app that registers a drain, grants it and gives each Host its login ([decision](docs/decisions/dev-makes-the-drain-role.md)).
- **`levee new --output .` adds its tools to the repository's own manifest**, at its root or in `.config`, never a second ([decision](docs/decisions/a-tool-manifest-shared-with-the-repository.md)).
- **`generate adapter`** marks `[SendId]` where the adapter passes the send id on, and writes a placeholder `<Name>:Url` for a port no setting selects, so the Host starts with only its key to set.

## Docs
- **Derived values:** a root a version-held operation names is keyed by a typed id of its own, and why ([decision](docs/decisions/a-roots-id-of-its-own-type.md)).
- **Jobs:** a compiled process discard; what `MayHaveReached` covers; `IJobPrincipals` for members' jobs; why `StartAsync` answers `Enqueued` ([decision](docs/decisions/start-answers-the-job-not-a-result.md)).
- **Inbound, testing, events, aggregates, providers, quickstart:** a source's naming, polls in tests, the S3 drain's `IAmazonS3`, `HoldAggregates` in the tables' own migration, what an `Acts.Once` read sees, and the changelog linked.
