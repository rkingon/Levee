---
bump: minor
---

## Upgrading
- **Sign-in's store has a migration (`20261228000000_StaffChoices`):** run the Tool before 0.29 Hosts start; a Host on a store
  without it doesn't start.
- **A delegate's MCP call of a tool its token lacks is challenged only where consenting again can give it the word**, its
  `scope` now that word beside what its consent holds; otherwise (a word the resource doesn't offer that caller, or its
  member's roles don't grant) the call answers its own refusal, as `tools/call`'s error, rather than `403`.

## Levee
- **`[property: HandsOutAccess]`:** on the input carrying the access words an operation hands out; a connected client
  lacking one its person could consent to is answered `403 insufficient_scope` naming it, so it asks and calls again
  ([guide](docs/sign-in.md#a-call-handing-out-words-its-connection-lacks)).

## Levee.Admin.Contracts
- **`levee.keys.issue` and `levee.clients.issue` mark the words they hand out:** a staff connection consented before them is
  challenged for them rather than refused `access.beyond_issuer` ([admin](docs/admin.md#credentials-asked-by-the-model-taken-by-the-person)).

## Levee.Identity.Host
- **The default consent page, grouped and selectable without script:** words grouped by what's before their first dot, each
  by its line, writes marked; Select all and Select none for the page and each group, and a count beside Allow, none needing
  script, none answering the consent ([decision](docs/decisions/a-consent-page-a-person-can-read.md)).
- **A staff reconnection starts from what was granted last time:** same client, resource and grant; a word new since is
  marked, a write ticked only if it was one then; revoking on Connected apps forgets it. `ConsentWord.New` and
  `ConsentWord.Group`, and `ConsentState.Select` with `SelectField`, for an app's own page ([decision](docs/decisions/a-staff-reconnection-starts-from-its-last-choices.md)).
- **A write is granted only from the page that showed it as one:** the consent's form carries what it showed, sealed.
- **The consent page appends its framing policy to the Host's `Content-Security-Policy`** rather than replacing it.

## Docs
- **A staff connection's own role in an organization:** held ([decision](docs/decisions/a-staff-connections-own-role-in-an-organization.md)).
