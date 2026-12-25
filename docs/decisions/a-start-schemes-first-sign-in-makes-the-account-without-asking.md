---
status: built
release: 0.24.0
from: a consumer
---

# A scheme added at start whose first sign-in makes the account without asking

Built: `o.SignIn.ExternalLogins().NewWithoutAsking(GoogleDefaults.AuthenticationScheme)` names a scheme added at start
whose login no account holds makes an account of its own at its first sign-in, as "new here" does, never asking "new here,
or add to an account?". Adding the login to an account the person has stays theirs to do, from that account's Logins page.
A name that isn't a scheme the sign-in page offers refuses the start; a scheme the app supplies says so itself, as it did
(`ProvisionedIn(partition, newWithoutAsking: true)`) ([Sign-in methods](../sign-in.md#sign-in-methods)).

**Why:** an app that signs in by Google alone asked every new person a question with one right answer: they can't have an
account by another way in, so "I have an account" led nowhere, and the question read as the app not knowing them. The
question stays the default because it's what keeps a person who signed up by a code from a second account when they try
Google; skipping it is the app's to choose, per scheme, as only it knows whether that person can exist. Supplied schemes
had it since [a tenant's provisioning](an-apps-external-schemes-supplied-as-it-runs.md); a scheme added at start had no
way to say it.
