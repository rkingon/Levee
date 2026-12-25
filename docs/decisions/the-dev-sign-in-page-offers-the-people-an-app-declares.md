---
status: built
release: 0.24.0
from: a consumer
---

# The dev sign-in page offers the people an app declares

Built: `Identity:Dev:People`, in the Host's `appsettings.Development.json`, lists the people a team signs in as under
`dotnet levee dev`, each an email or a subject, a name and claims; the dev provider's page offers each first, in the order
written, as a single choice, and `dotnet levee dev signin --as` naming one's email or subject signs in as that person,
claims too. A declared person's first sign-in makes their account without asking "new here?", so the account is simply
there. Each is held as the page holds what's typed, and a subject declared twice refuses the start; read as the page is
shown, so one added while dev runs is offered at the next sign-in ([sign in](../dev.md#sign-in)).

**Why:** a person whose sign-in the app judges by a claim (Google's `hd`, a tenant's groups) was typed on the page, claims
and all, at every sign-in, then asked whether they were new: the page's recent identities are the Host's memory, which every restart of `dotnet watch`
clears, and an arm named only an email or a subject, never a claim. Who the app's people are is the app's, written once
beside its other development settings, for everyone who runs it.
