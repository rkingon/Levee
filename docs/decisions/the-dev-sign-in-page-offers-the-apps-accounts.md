---
status: built
release: 0.24.2
from: the maintainer
---

# The dev sign-in page offers the app's accounts, from one list

Built: under `dotnet levee dev`, the dev provider's page offers the app's accounts that hold a login of the scheme, as the
provider last signed each in (email, name, claims), beside the people the Host declares and those used lately, all in one
dropdown with one "Sign in". The provider keeps who it answered as with the login as it's added or signs in, in Identity's
own token table, so a restart forgets no one the database holds; a login from before is offered by its subject alone. An
arm naming an account's subject or email signs in as it last signed in ([sign in](../dev.md#sign-in)).

**Why:** what the page offered was the people a team declares and the identities the Host remembered, so without
`Identity:Dev:People` every restart of `dotnet watch` meant typing each person again, claims and all, though the database
already held them. Who has signed in is the database's to say. Identity's token table is its own place for what a
provider said of an account, so nothing new is migrated for a page dev alone maps.
