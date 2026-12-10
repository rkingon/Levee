---
status: built
release: 0.12.0
from: a trial
---

# A new app's caller fixed to one tenant, rewritten by every app that has members

Built: `dotnet levee new` writes its caller as a person, `[SignedIn(Caller.Person)] Member(string Subject) : Principal,
IMemberPrincipal`, made from the token's `sub` alone, the record Levee.Identity's sign-in makes too once the app moves to
it. Its roles are declared on `AddLeveeOperations` (`owner`, granting `owner` and `member`; `member`), and the database
holds a member to the tenants they belong to (`scope.member`) and to what their role grants (`scope.role`). The access
policy grants a member by kind (`member` anywhere the database holds them; `owner` in a tenant or at a parent's level,
where the database checks their role, never across every scope nor on a write that makes its caller a member,
`(request.Scope.Key ?? request.Scope.Parent) is not null && request.Operation.Joins == Join.None`) and `AccessPolicyTests` holds those grants; the pipeline fixture grants a test's first
membership as the owner (`pipeline.MemberAsync(tenant, subject, role)`); a web's Development sign-in asks for `sub` alone,
or `tenant` too in an app made before whose Host still reads it.

**Why:** the scaffold's `Member(Subject, Tenant)` is the caller fixed to one tenant that LEVEE044's explanation calls
wrong; every agent of wave 0's trial rewrote it, the access policy, its tests and the web's sign-in fields before its first
membership could work.
