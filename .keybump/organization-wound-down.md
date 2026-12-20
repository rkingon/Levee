---
bump: minor
---

## Upgrading
- **Levee.Invitations' and API access' schemas are at version 4, and Levee's has `levee_parent_end`:** add a migration
  (`dotnet ef migrations add Levee020`) whose `Up` is `migrationBuilder.UpgradeLeveeSchema()` (`UpgradeLeveeSchema("<schema>")`
  where Levee is in a schema of the app's), then run the 0.20 Tool, its migrations, modules and grants, before rolling 0.20
  Hosts, which refuse to start on a module of an earlier version; without the migration the modules install and
  `EndParentAsync` is refused until it runs. A 0.19 Host runs beside it unchanged. An app's own `IMemberships` compiles as it is, and refuses
  `EndParentAsync` with the fix until it implements it.

## Levee
- **`IMemberships.EndParentAsync(organization)`:** from a platform write naming an organization, every member removed, the
  last owner included, every client registered at it revoked and every pending invitation to it ended, at once; the app
  retires its own rows of it in the same handler. Refused, nothing changed, while a project under it would be left with no
  owner, or a credential receipt for a client at it is open. While its write commits it holds every project's membership
  change, every project's move, every credential receipt, every client issued and, where the app issues clients, every one
  the platform revokes still, and the organization's own clients, a token issued to one included, not by itself a token to
  another organization's client: keep what follows it in the write short
  ([An organization ended](docs/security.md#an-organization-ended),
  [the decision](docs/decisions/an-organization-wound-down.md)).
- **`scope.parent_held`:** an organization's ending refused while a project relies on its owner or a receipt to it is open.

## Docs
- **An organization ended:** the platform's write closing an organization with Levee's rows and the app's, compiled
  ([Security](docs/security.md#an-organization-ended)).
