---
bump: minor
---

## Upgrading
- **A provider that keeps answers needs this release's schema:** `LeveeSchema.Upgrade` (and the grants after it) adds
  `levee_kept_token` and its three functions; a Host with a kept action doesn't start on an installation without them, nor
  without a Data Protection key ring. Nothing changes for a provider that keeps nothing.

## Levee.Http
- **`[ProviderAction(..., Acts.Reads, Keeps = true)]`:** a vendor's answer kept for the time its reply decides
  (`reply.Read<T>().KeepFor(time)`, `reply.KeepFor<T>(value, time)`), looked up at the send after every hold and the
  credential judged, so asking again sends nothing whatever's been written since; keyed by scope, holder, the credential's
  row (never its secret), the action, the request and the record's shape, sealed in the `IDistributedCache` HybridCache
  keeps in (the keyed one `HybridCacheOptions.DistributedCacheServiceKey` names, else the app's own); a billed hit told as
  `saved` ([Vendor calls](docs/providers.md#a-vendors-answer-kept)).
- **`ProviderRequest.Fresh()`, `ProviderClient<T>.ForgetAsync`:** ask again and replace what's kept; forget by credential
  row or by request, committed with the forgetting write.
- **`KeepsAcrossScopes`, `KeepsVersion`:** one row's answer shared across scopes (the holder still apart); every key of an
  action moved when its read maps differently.

## Levee.EntityFrameworkCore
- **`levee_kept_token`:** the tokens every kept answer's key holds, read in the operation's transaction and replaced by a
  forget, through `levee_kept_tokens`, `levee_kept_forget` and `levee_kept_refresh` alone.
- **Kept answers in the app's shared store, or this process's memory:** where HybridCache keeps in no `IDistributedCache`
  (none registered, or only .NET's in-memory one, a web Host's default), each process keeps its own; an answer over the
  shared store's largest entry isn't kept, logged once a process.

## Levee.Testing
- **`AddLeveeVendorWire` keeps a kept action's answers in memory:** an adapter's test sees its second call answered, and
  forgets at once.

## Levee.Analyzers
- **LEVEE290, LEVEE291, LEVEE292:** only a read keeps its answer; its time is said by `KeepFor` in the kept action's own
  static read; a kept request carries no secret but its credential.

## Docs
- **Caching and Vendor calls say when to keep a read's result and when a vendor's answer**
  ([decision](docs/decisions/a-vendors-answer-kept-at-its-action.md)).
