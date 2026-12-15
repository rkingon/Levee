---
status: built
release: 0.15.0
from: the maintainer
---

# An app's credentials carry its own prefix, not Levee's

Built: the credentials an app hands out are written with leads it declares, `o.CredentialLeads(new CredentialLeads {
RegisteredClients = new("acme_"), ThirdPartyClients = new("acmec_"), ApiKeys = new("acmek_") })`, and Levee has none of
its own: an API key is `acmek_<public id>_<secret>`, a registered client's id `acme_<public id>` and its secret
`acme_<secret>`, a client a third party registers at `connect/register` `acmec_<id>`. Each kind has the lead it issues
under and the leads it retired, still read, so a key or a client the app issued before a rename keeps working. A lead is
3 to 16 of `a-z`, `0-9` and `_`, a letter first and `_` last, and none is another's, or the start of another's, across
every kind. The leads are declared once, and the owner writes the same into the database after migrating,
`LeveeSchema.CredentialLeads(...)`, which a write registers a client under (the issued lead alone) and the owner adopts
no id under; a Host whose leads differ from the database's doesn't start, nor one that reads keys (`AddLeveeApiKeys`) or
registers third parties' clients (`DynamicRegistration()`) with no lead for them, and issuing a kind with none is refused
at the call. `levee new` declares the app's leads from its name, once, `<App>Credentials.Leads` in its Contracts: the
composition passes it, the Tool writes it after its migrations on every run, and the pipeline fixture writes it as the
Tool does, so moving a lead is an edit of that declaration alone. An app whose migrations write them instead writes them in
a migration per change, as literals. `dotnet levee dev` and `db leads` write and print the leads the composition declares
in the lambda `AddLeveeOperations` is passed, and nothing where they're declared on a condition (a branch, `#if`, an
earlier `return`), whose leads would be one way's. A client's tokens name it by whether the owner adopted it, read from
its row, never by its id's spelling, so no change of the leads moves a subject. A key keeps the lead it was issued under
on its row and is read under that lead alone, so its public id and secret under another lead the app lists are no key.
The owner's write is refused where it would drop a lead a client was made under, revoked or not, or a live key was
issued under, or take one an adopted id starts with; it and an adoption take one lock for the database first, so neither
misses the other in flight, and Levee's schema and its upgrade take it before anything else, in a DO block so an app's
migrations still apply as EF's idempotent script. An installation upgraded from 0.14.0 holds clients under `lvs_` and
keys under `lvk_` (a key's lead filled in as `lvk_`), which the upgrade lists nowhere: a Host doesn't start on a
database holding a credential under a lead it doesn't list, naming the owner's write that keeps it retired.

**Why:** a credential that leaks should name the app that issued it, and a secret scanner (GitHub's custom patterns,
GitGuardian's) should match the app's own and nobody else's: every app on Levee writing `lvk_` and `lvs_` made both
false. The database judges what a write registers, so it reads the leads the owner wrote rather than a constant, and
the Host is held to them as it starts rather than finding out at its first client.

Not taken:
- **Levee's leads as the default:** a default would be what every app ships unchanged, which is what this removes.
- **The leads baked into Levee's functions at install:** the owner's adoption, which runs without the app's options,
  reads the same table, and a change of the leads is a migration rather than a reinstall.
- **A rule for the leads written in source:** the options refuse a lead that isn't one as the Host starts, and the
  database's leads, which no analyzer sees, are the half that can differ.
- **The leads in a migration alone, for every app:** a scaffold has no migration until the app writes its first, so its
  Host and its tests would start with none; and a Tool holding a copy of its own put back the old leads on every run
  after a migration moved them, the Host's Fix looping. One declaration the Tool reads can't differ from the Host's.
- **The declaration in the Adapters project:** a Host that composes itself reads nothing of an Adapter's (LEVEE013);
  Contracts is what the Host, the Tool and the tests all reach, and a lead is what a client sees on each credential.
- **Telling at start which kinds an app's operations issue:** an issue with no lead is refused at the call instead, with
  the declaration it lacks; the scaffold declares every kind from the start.
