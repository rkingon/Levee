---
bump: major
---

## Upgrading
- **An app declares the prefixes of the credentials it hands out; Levee has none of its own:** where it composes,
  `o.CredentialLeads(new CredentialLeads { RegisteredClients = new("<app>_"), ThirdPartyClients = new("<app>c_"), ApiKeys = new("<app>k_") })`,
  and the same leads in an owner's migration, `migrationBuilder.Sql(LeveeSchema.CredentialLeads(...))`, after
  `UpgradeLeveeSchema()` and before Levee's grants run again. A Host whose leads differ from the database's doesn't
  start, nor one that reads API keys (`AddLeveeApiKeys`) or registers clients at `connect/register` with no lead for
  them; `IApiKeys.IssueAsync` and `IRegisteredClients.IssueAsync` with none are refused at the call
  ([an app's credentials carry its own prefix](docs/decisions/an-apps-credentials-carry-its-own-prefix.md)).
- **Levee's schema is upgraded, as the owner, before a Host starts:** it adds `levee_credential_lead`, read by the
  runtime role through `levee_credential_leads()` (granted by Levee's grants), and `levee_registered_client.adopted`,
  which a row from before takes from 0.14.0's spelling of a client Levee made.
- **A registered client's secret carries its lead too**, so a secret scanner matches the secret, not only the public id.
- **An adopted client's id may start with `lv` and a letter again**; it may not start with a lead of the app's, of any kind.

## Levee
- **`CredentialLeads` and `CredentialLead(current, params retired)`, declared with `LeveeOptions.CredentialLeads(...)`:**
  each kind's lead issued, and those it retired, still read; each 3 to 16 of `a-z`, `0-9` and `_`, a letter first and
  `_` last, none another's or the start of another's, refused as the Host composes otherwise.

## Levee.EntityFrameworkCore
- **`LeveeSchema.CredentialLeads(leads)`:** the owner's write of the app's leads, refused where it drops a lead a client
  was made under (revoked or not; keep it retired) or takes one an adopted client's id starts with. A client is
  registered under the issued lead alone, and its tokens' subject is read from its row, never its id's spelling.
- **A Host checks the database's leads as it starts**, refusing with the migration that writes its own.

## Levee.AspNetCore
- **An API key is read under its kind's issued or retired lead**, its row found by its public id.

## Levee.Identity
- **A client a third party registers at `connect/register` is named under the app's lead.**

## Levee.Cli
- **`levee new` declares the app's leads from its name** (`acme_`, `acmec_`, `acmek_`), the same in its composition, its
  Tool and its pipeline fixture; `dotnet levee dev` writes the leads an app declares where neither its migrations nor its
  Tool do, and `dotnet levee db leads` prints the owner's SQL that writes them.

## Docs
- **[Sign-in](docs/sign-in.md#your-credentials-prefix):** the app's credential prefixes, and registering them with a
  secret scanner.
