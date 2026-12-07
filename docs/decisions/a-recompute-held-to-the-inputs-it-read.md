---
status: built
release: 0.9.0
from: the maintainer
---

# A recompute held to the inputs it read

Built: the model names the members a derived value reads, `e.HasInputs("estimate", c => new { c.Rate, c.Allowance })`,
and a child row's with `.WithParts(r => r.Steps, s => s.Hours)`, and the read's adapter takes their fingerprint, `await db.InputsOfAsync(campaign, "estimate", ct)`, read in one statement
with the root's version and its child rows' (a root that moved since it loaded is stale; child rows loaded in part are a bug).
An `IReadVersionedOperation<TId>` carries it as `ReadInputs`: its commit takes the root `for share` and, where its version moved,
compares the inputs as they're stored then, refusing `store.stale` only when they moved. A root seen at another version as it
loads isn't refused there; the commit decides. Values are fingerprinted as stored, rendered alike whatever the session (a number
at its least scale, a time at UTC, an interval as its months, days and time).

**Why:** a value derived from an aggregate is right for the inputs it was computed from, not for every write of its root, and
every app wrote the same loop (refused `store.stale`, read again, compare its inputs, publish again). The root keeps one version;
[the decision against a second one](a-write-held-to-a-root-it-only-reads.md) stands: the fingerprint is computed from the
columns the model names, never a column every write must remember to move. A value that reads anything beyond its named inputs
(another table, a member not named) keeps `ReadVersion` alone.
