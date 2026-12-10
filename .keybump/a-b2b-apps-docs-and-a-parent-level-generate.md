---
bump: minor
---

## Levee.Cli
- **`dotnet levee generate operation ... --parent-by Organization`** writes an operation at a parent's level
  (`Level = ScopeLevel.Parent`, its input an `IParentScopedOperation`), its handler and its tests; a subscription there
  is refused ([its decision](docs/decisions/generate-an-operation-at-a-parents-level.md)).
- **The scaffold's access policy says a member sending a platform operation is `scope.member`**, judged before the
  policy is asked, not the policy's refusal.

## Docs
- **[Sign-in](docs/sign-in.md#staff-granted-by-the-platform):** the first staff grant is sent by the platform's own
  server, its client registered by the Tool (`PlatformClientAsync`).
- **[Sign-in, from the scaffold](docs/sign-in.md#from-the-scaffold):** each web moves to `AddLeveeSignIn` too, and the
  Tool registers it; a web left on Development's sign-in signs no one in to the Host.
- **[Clients, over HTTP](docs/clients.md#over-http):** `POST /ops/{name}`, the input as the body, the answer and the
  problem a refusal is.
- **`EnableScopeParents`** names the policies its table may be under (`EnableScopePartitionReadOnly`,
  `EnableScopeParentIsolation`, `ShareAcrossScopes`), as the database holds it.
- **Held:** a PascalCase provider `Naming`, and a `Levee.Testing` helper proving a staff match.
