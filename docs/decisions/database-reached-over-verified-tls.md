---
status: built
release: 0.13.1
from: a trial
---

# The database reached over verified TLS outside Development, from settings, refused at start otherwise

Built: `LeveeDataSource.Create(configuration, environment, "<login>")` is the one way a data source is made. It reads
what every login shares under `Postgres` (`Host`, `Port`, `Database`, `RootCertificate`, `SslMode`) and the login's own
under `Postgres:Logins:<login>` (`Username`, `Password`), names every setting missing at once, and makes
`SSL Mode=VerifyFull` outside Development (Prefer in it, unless `Postgres:SslMode` says), with `GssEncryptionMode=Disable`.
A Host's start, outside Development, holds every data source Levee is handed (the app's context, a separate context,
Oxbow's, a drain's) to `VerifyFull` with a root certificate that can be read, and refuses with one message naming each
that isn't, before any of its checks connects; a connection the start didn't reach is held before its first operation. A server certificate the root doesn't sign is refused by the start's
first connection, saying what it was checked against. A Tool, which has no start, is refused as its data source is made,
and `LeveeOwner.AcrossScopesAsync` refuses an owner's transaction that isn't verified unless the data source that opened
it is one `LeveeDataSource` made and let connect unverified as it made it (in Development, or verified elsewhere): judged
by that source, never by its settings, so a connection opened by hand with the same settings is held to its own. LEVEE040 refuses a data source or connection made from a connection string by hand where the app composes or
connects. A Unix socket passes; a data source verified some other way says so, `o.VerifiedElsewhere = "<why>"`, and the
Host's start says it again, with the reason, every time. `dotnet levee dev`, `Levee.Testing` and the scaffold give and
read these settings; `LeveePostgres` serves verified TLS, so a test's Host connects as production's does.

**Why:** every app ended up writing the same check by hand (a mode and a root certificate refused outside Development, a
settings record its composition built the connection string from), or shipping `SSL Mode=Prefer`, the default every
example showed, which encrypts if the server offers and never checks who answered. This was declined earlier in this
release as the connection string's, and each reason no longer holds. A socket isn't confused with a mistake: it's seen by
its host and passes. A sidecar proxy isn't a switch that's turned off where it's wrong: it's said on the one data source
it's true of, with why, and said again at every start, so it's read in review and in the logs. And it is code that
compiles wrong now: a data source from a connection string is refused at the build (LEVEE040), so the settings and the
mode are Levee's to hold. Settings rather than one connection string, because a deployment's secret store hands a
login's username and password as fields (RDS's managed secret, its JSON keys), which an orchestrator can't join into one
string, and the logins share a server and a CA. VerifyFull alone, never VerifyCA: a cloud's bundle (RDS's) signs every
instance in the region, so VerifyCA takes any of them for this one. A root certificate isn't required: VerifyFull with
none verifies against the OS's trust store, which holds a public CA's (Azure's, Neon's), and one that doesn't is refused
by the handshake at start. The environment is the host's (`IHostEnvironment`), never read from the process, so a test's
host and the data source agree; only Development relaxes it, since a deployment misnamed anything else would relax it too.

The connection Levee writes beside an operation's (a billed send's record) is a pool of its own: for a data source
`LeveeDataSource` made, one built the same way, since a clone of a connection keeps the data source's SSL options and
client certificate callbacks but not a root certificate callback, whose handshake then failed.
