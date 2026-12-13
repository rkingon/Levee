---
bump: major
---

## Upgrading
- **An app declares the prefixes of the credentials it hands out; Levee has none of its own:** once, in a property it
  composes with, `o.CredentialLeads(<App>Credentials.Leads)`, `public static CredentialLeads Leads { get; } = new
  CredentialLeads { RegisteredClients = new("<app>_"), ThirdPartyClients = new("<app>c_"), ApiKeys = new("<app>k_") }`, and
  the owner writes the same after `UpgradeLeveeSchema()` and before Levee's grants run again: its Tool, from that
  declaration, `LeveeSchema.CredentialLeads(<App>Credentials.Leads)`, or, where the app's migrations write them instead, a
  migration of their own, `migrationBuilder.Sql(LeveeSchema.CredentialLeads(...))`. A Host whose leads differ from the database's doesn't
  start, nor one that reads API keys (`AddLeveeApiKeys`) or registers clients at `connect/register` with no lead for
  them; `IApiKeys.IssueAsync` and `IRegisteredClients.IssueAsync` with none are refused at the call
  ([an app's credentials carry its own prefix](docs/decisions/an-apps-credentials-carry-its-own-prefix.md)).
- **Levee's schema is upgraded, as the owner, before a Host starts:** it adds `levee_credential_lead`, read by the
  runtime role through `levee_credential_leads()` and `levee_credential_leads_unlisted()` (granted by Levee's grants),
  `levee_registered_client.adopted`, which a row from before takes from 0.14.0's spelling of a client Levee made, and
  `levee_api_key.lead`, the lead a key was issued under, `lvk_` for a row from before. `levee_api_key_issue` and
  `levee_api_key_resolve` take the lead (0.14.0's signatures are dropped: a 0.14 process doesn't run beside 0.15).
- **The leads the upgrade's rows were made under are kept by the owner:** 0.14 issued registered clients under `lvs_`
  and API keys under `lvk_`, which the upgrade lists nowhere; the owner's leads keep them retired behind the app's own,
  `RegisteredClients = new("acme_", "lvs_")`, `ApiKeys = new("acmek_", "lvk_")`, and the Host declares the same. A Host
  doesn't start on a database holding a client, or a live key, under a lead it doesn't list, naming each and the write
  that keeps it ([deploying](docs/deploying.md#from-014-to-015)).
- **A registered client's secret carries its lead too**, so a secret scanner matches the secret, not only the public id.
- **An adopted client's id may start with `lv` and a letter again**; it may not start with a lead of the app's, of any kind.

## Levee
- **`CredentialLeads` and `CredentialLead(current, params retired)`, declared with `LeveeOptions.CredentialLeads(...)`:**
  each kind's lead issued, and those it retired, still read; each 3 to 16 of `a-z`, `0-9` and `_`, a letter first and
  `_` last, none another's or the start of another's, refused as the Host composes otherwise.

## Levee.EntityFrameworkCore
- **`LeveeSchema.CredentialLeads(leads)`:** the owner's write of the app's leads, refused where it drops a lead a client
  was made under (revoked or not; keep it retired) or a live key was issued under, or takes one an adopted client's id
  starts with. A client is registered, and a key issued, under the database's issued lead alone, and a client's tokens'
  subject is read from its row, never its id's spelling.
- **The owner's write of any schema's leads, `LeveeSchema.Create`/`Upgrade` and `LeveeOwner.AdoptClientAsync` take one
  database-wide lock first**, so an adoption and a schema's first leads, each in flight, wait for each other rather than
  both committing what either alone would refuse. `Create` and `Upgrade` take it in a DO block, so an app's migrations
  still apply as EF's idempotent script (`dotnet ef migrations script --idempotent`), over a fresh database or an earlier
  deploy's, and again.
- **A Host checks the database's leads as it starts**, refusing with the migration that writes its own, and refusing a
  database holding a client or a live key under a lead it doesn't list.

## Levee.AspNetCore
- **An API key is read under the lead it was issued under alone**, issued or retired, its row found by its public id and
  that lead: presented under another lead the app lists, it's no key, and a stream's recheck reads it the same way.

## Levee.Identity
- **A client a third party registers at `connect/register` is named under the app's lead.**

## Levee.Cli
- **`levee new` declares the app's leads from its name** (`acme_`, `acmec_`, `acmek_`), once, `<App>Credentials.Leads` in
  its Contracts, which its composition passes and its Tool and pipeline fixture write; `dotnet levee dev` writes the leads an app declares where neither its migrations nor its
  Tool do, and `dotnet levee db leads` prints the owner's SQL that writes them; both read the composition's own
  declaration (in the lambda `AddLeveeOperations` is passed, or the property it names, declared in its project or one it
  references, each lead a plain literal), never a migration's, and write nothing where they can't read it whole, nor
  where it's declared on a condition (a branch, `#if`, a loop, `?`, a `try` with a `catch`, an earlier `return`), which
  `db leads` says.

## Docs
- **[Sign-in](docs/sign-in.md#your-credentials-prefix):** the app's credential prefixes, and registering them with a
  secret scanner.
