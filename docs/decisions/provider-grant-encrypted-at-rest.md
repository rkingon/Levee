---
status: built
release: 0.0.1-alpha.6.1
from: the maintainer
---

# A vendor's OAuth grant encrypted where it's kept

Built: Levee.Http encrypts a connection's grant with the app's ASP.NET Core Data Protection before any store sees it
(Postgres's, the in-memory one, a store of the app's), under a purpose of the grant's own key (the provider, the scope
and the connection), so a grant copied to another row reads as none. The key ring is the app's: `AddLeveePostgres`'s
store keeps it beside the grants, in `levee_key_ring`, which the runtime role only reads and adds to through Levee's
writers, unless the app keeps it elsewhere (`PersistKeysTo...`); a store of the app's keeps none, so the app says where.
Outside Development, a Host that refreshes connections' grants doesn't start until the ring is kept where every node
reads it, its keys are protected by a key-encryption key of the app's (`ProtectKeysWithAzureKeyVault`,
`ProtectKeysWithCertificate`, an `IXmlEncryptor` over its cloud's key service), and the app is named
(`SetApplicationName`, never blank), and no key it holds keeps its secret in the clear (a ring made in Development, or a
key `NullXmlEncryptor` wrapped, judged by the decryptor a key names): Data Protection never protects a key once it's
kept, so the start names the keys the owner takes out, where, and what else ends with them. Development may keep it
unprotected, held there by that check. In any environment, a Host doesn't start on a ring holding a key it can't
unprotect, before it makes a key no other node reads, or where grants would be protected by a provider other than the
ring (an ephemeral one), which the start finds by protecting a probe and reading its key; and where the ring is the
grant store's, the Host's start makes its first key (or one to replace keys all expired) while it holds the ring alone
across nodes (a transaction's advisory lock in Postgres, the ring read and written on the connection that holds it, so a
pool of one connection doesn't wait on itself), unless `AutoGenerateKeys` is off, when a ring with no key in use is
refused, so nodes starting at once on an empty ring share one key rather than each making its own. Data Protection's
rotation keeps the keys before, so a grant written under one still reads, and each refresh writes it again under the
current key. A grant a node can't read answers `provider.not_connected`, with an Error naming the provider and the
connection, and is kept as it was. Grants written in the clear before this existed only in an unreleased build, so
nothing migrates them; one read now is unreadable, and answers the same.

Held: a ring kept where it's encrypted already (a parameter store's secure string, a vault's secret) still has its keys
protected, `ProtectKeysWith...`: Levee can't see what a repository does with what it's handed. A grant is re-protected
when it's refreshed, not as it's read: a read holds no lease to write under.

**Why:** a refresh token is a standing credential to a tenant's account at the vendor, so it shouldn't be readable
wherever the database is. Encrypting before the store makes it hold for every store, and the store's contract (opaque
bytes) already left room for it. The hard part was the ring: Data Protection's default, a directory on each node, loses
every grant on the first deploy to a new node, which is worse than the risk it covers, so the ring defaults to where the
grants already are, every node's and kept across deploys, and a ring there is only safe once its keys are protected by
what the database doesn't hold, which is the app's choice and is checked, not assumed. Data Protection makes a key at a
node's first use when none is in use, and reloads its ring for a key it doesn't know only in its first two minutes, so
two nodes starting at once on an empty ring each made a key, and once those minutes passed each answered the other's
grants `provider.not_connected` until the ring's daily reload: a fresh install, the first one anyone tries, failing half
its sends for a day. A writer refusing a second "first" key would leave the losing node's protect to fail and nothing in
Data Protection to reload it; the start already checks what the Host reaches before it listens, so it makes the key
there, under the ring's hold. A node with the wrong key-encryption key would make a key only it reads and add it to
every node's ring, and a node in another directory protects under another application, so both are refused at start
rather than found grant by grant. A grant that can't be read is a fault of the ring as often as of the grant, so it's
never forgotten, and never taken for none in silence.
