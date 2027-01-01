---
status: built
release: 0.35.1
from: the maintainer
---

# An app people just sign in to, with no organizations

Built, as a documented shape and a need in the brief, with no API of its own: each person is a tenant of one. Its key is
their subject, a founding write (`Joins = Join.Found`) opens it after their first sign-in, and the app's access policy grants
a person only the scope whose key is their subject, so a second member, however added, is refused
([An account of each person's own](../security.md#an-account-of-each-persons-own)).

**Why:** membership, founding and row-level security already hold it, but nothing said so, and an agent left to work it out
may take "no organizations" for "no tenants" and filter shared tables by a user id, which compiles and isolates nothing.
That an account has one person stays the policy's: a rule can't tell an app that will never share from one that will.
