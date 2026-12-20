---
status: built
release: 0.20.0
from: the maintainer
---

# A third-party client acting in a partition's sub-scopes (`acme:live`)

Built, where the Host composes Levee.Identity's provider (Levee.Identity.Host): `o.ThirdPartyClients(t => t.Subscopes("live",
"test"))` names the sub-scopes a consent offers beside each partition the member belongs to:
`acme`, `acme:live`, `acme:test`, each key formed by `WorkScope.Partitioned`. The offer is kept with the request as it's
asked, and the answer must name one of those keys. The member's role in the key's partition must grant every word asked.
The consent, its tokens and the delegate carry that exact key, compared exactly as every credential's is: a consent in
`acme:live` reaches neither `acme` nor `acme:test`. The dispatcher reads the member's role there on every call, and a
member no longer in the partition is refused at once and their consent ends at its next refresh. Without
`Subscopes`, consent offers the partitions alone, as before. The consent page names a sub-scope by its partition's name,
`Acme (live)`, where the app names partitions (`t.PartitionNames(...)`), else by its key, `acme:live`.

Still held: a consent in `acme` reaching its sub-scopes
([its record](a-consent-reaching-its-partitions-subscopes.md)).

**Why:** a client could act at no sub-scope at all, though a key or a registered client can be issued at one. A consent
at `acme:live` names one place, as a key does, and gives a member's consent no more reach than the same member's key has.
