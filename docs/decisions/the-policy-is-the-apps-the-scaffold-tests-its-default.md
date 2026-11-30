---
status: held
release: 0.0.1-alpha.6
from: a trial
---

# A rule that refuses an access policy granting a member without comparing their tenant with the scope

No rule: the policy is the app's (`IAccessPolicy`), and what a tenant is, which claim names it and which grants compare it
with the scope is the app's tenancy, which no analyzer can know. The scaffold instead ships tests of its default policy
(`tests/<App>.Tests/AccessPolicyTests.cs`): a member is granted their own tenant's scope and refused another tenant's, the
platform's (every tenant's) and an anonymous caller is refused all but no one's scope. Deleting the comparison fails the
app's tests, not its build. `Levee.Testing`'s `AccessRequests.For(access, principal, scope)` makes the request the
dispatcher asks, so each grant the app adds gets its tests the same way.

**Why:** a rule that guessed at tenancy would refuse a legitimate policy (an operator's, a partner's, a tenant hierarchy)
or pass a wrong one that compared the wrong claim. What holds a member to their tenant once the policy grants a scope is
the database (row-level security); what decides the scope is the app's, so the app's tests hold it.
