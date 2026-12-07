---
bump: minor
---

## Upgrading
- **The once markers need this release's schema and grants:** run `LeveeSchema.Upgrade` (`migrationBuilder.UpgradeLeveeSchema()`) and the runtime role's grants (`dotnet levee db grants`) before a Host that declares an `Acts.Once` action starts, or one that calls `IExternalEffects` serves; a Host doesn't start while the runtime role may write `levee_once` past its writers.
- **A read handed to `SendAsync` that only throws (`_ => throw ...`) names its parameter's type**, `(ProviderReply _) => throw ...`: it would bind to the overload with a landed read as well.

## Levee
- **`IExternalEffects.OnceAsync(effect, key, act, landed, ct)`:** an effect outside `Levee.Http` done once per key from an External operation's handler, its marker committed before it acts; a run that may have acted reads `landed` (`Landing.Of`, `Landing<T>.Absent`, `Landing<T>.Unknown`) and acts again only on absent, else answers `effect.may_have_acted` ([decision](docs/decisions/interrupted-run-of-an-external-operation.md)).
- **`IExternalEffects.PendingAsync` and `SettleAsync(marker, landed, ct)`:** the platform's operator lists the pending markers and settles one, in a platform write.
- **`effect.in_flight` and `effect.may_have_acted`:** another run holds the effect's key; it may have acted and nothing says whether.
- **A job's discard is told an effect done once may have acted** (`JobDiscarded.MayHaveReached`): its marker landed, or pending once handed over.

## Levee.Http
- **`Acts.Once`:** an action the vendor holds to no key, held to one send per key by Levee's marker, sent `SendAsync(request.WithIdempotencyKey(sendId), landed, ct)`; its claim is checked at the last handler before each hand-off, the wire's 2xx lands it (and its 401 leaves it unsent) whatever is thrown after, and a later run sends again only where its read says absent, once the call's `TotalTimeout` has passed since the earlier hand-off ([decision](docs/decisions/vendor-without-a-header-idempotency-key.md)).

## Levee.EntityFrameworkCore
- **`levee_once`:** the markers, written through Levee's writers beside the operation, read by the runtime role held to its scope, swept 30 days after they end with the expired keys, once their job's end is recorded; a partition with one is taken to a founding.

## Levee.Testing
- **`services.AddLeveeOnceRecorder()`:** an `Acts.Once` action's marker kept in memory for a test of the adapter alone, inside `AdapterOperation.Enter()`; assert its `Marks`.

## Levee.Analyzers
- **LEVEE023 holds an `Acts.Once` action as keyed,** its key reading a `[SendId]` parameter, and refuses one sent without its landed read; LEVEE004 refuses SQL calling the markers' writers.

## Docs
- **[Vendor calls](docs/providers.md#an-action-the-vendor-holds-to-no-key) and [Jobs](docs/jobs.md#an-effect-done-once):** an action and an effect done once.
