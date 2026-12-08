---
status: built
release: 0.11.0
from: a consumer
---

# A catalog listing a caller what its admission refuses

An `IAdmission` answers `ListsAsync(operations, context)` beside `AdmitAsync`, a default member listing every operation
it's handed, so an admission that doesn't answer lists as before. `GET /ops` and `Levee.Mcp`'s `tools/list` hand it
what the access policy listed and leave out what it doesn't answer. Every admission that answers is asked once per
listing, with the whole list, all of them in one read-only unit of work of their own at the caller's own scope (an
`IScopedPrincipal`'s key, an `IParentScopedPrincipal`'s parent, otherwise none); nothing opens where none answers. It only
hides: what it answers beyond what it was handed is ignored, and every call is still judged by `AuthorizeAsync` and
`AdmitAsync`, as it was.

**Why:** a caller the admission refuses (a suspended organization's member) shouldn't be shown a catalog of what it
can't call. The listing asked the policy alone (`Dispatcher.ListedAsync`), so an admission's refusal never reached it.
`AdmitAsync` judges a call's input, which a listing doesn't have, and asking it with one made up would judge what no
caller sent ([as the policy's listing found](tools-listed-by-the-callers-grants.md)); what an admission can say at a
listing is what it refuses whatever the input, so it's a member of the same interface, beside the check it must agree
with. That's almost always about the caller (suspended, still an operator), one read whatever the catalog's length, so
it's asked for the whole list at once rather than an operation at a time, which would read once per operation. Its
reads need a transaction, and a listing has no input to name a scope, so its one transaction is at the only scope the
listing knows, the caller's own, read-only so a write fails at the database, and never every scope's. An admission that
decides by what's asked (a lease, a note's state) can't answer, so its operations stay listed and their calls are
refused as before. No rule: LEVEE117 already holds what an admission holds, and which operations an admission refuses
whatever the input is no analyzer's to compare with its `AdmitAsync`; its tests do.
