---
bump: minor
---

## Upgrading
- **An app made before keeps its caller as it wrote it.** To take the new scaffold's shape: `Member(string Subject)` marked
  `[SignedIn(Caller.Person)]` and an `IMemberPrincipal`, `Authentication.Principal` reading `sub` alone, the roles on
  `AddLeveeOperations` (`o.Membership(m => m.Role("owner", "owner", "member").Role("member", "member"))`), the policy
  granting `("member", Member)`, and `("owner", Member)` in a tenant or at a parent's level, never across every scope nor
  on a write that makes its caller a member
  (`when (request.Scope.Key ?? request.Scope.Parent) is not null && request.Operation.Joins == Join.None`), each web's
  Development sign-in asking for `sub` alone. A web `generate web` adds to an app whose Host still reads a `tenant` claim asks for it too.

## Levee.Cli
- **`dotnet levee new` writes its caller as a member:** a person signed in, by `sub` alone, the database holding them to the
  tenants they belong to and their role there; the access policy granting by kind, `AccessPolicyTests` holding it; the
  pipeline fixture's `Owner` and `MemberAsync(tenant, subject, role)` for a test's first membership; each web's
  Development sign-in asking for `sub` alone ([its decision](docs/decisions/a-new-apps-caller-is-a-member.md)).

## Levee.Testing
- **`AccessRequests.For(access, principal, scope, joins)`:** a policy's test of a write that makes its caller a member.

## Docs
- **[Quickstart](docs/quickstart.md), [Webs](docs/web.md), [Sign-in](docs/sign-in.md#from-the-scaffold),
  [Testing](docs/testing.md#the-access-policys-own-tests):** the scaffold's member, its first membership and its
  Development token (`dotnet levee token sub=ada`).
