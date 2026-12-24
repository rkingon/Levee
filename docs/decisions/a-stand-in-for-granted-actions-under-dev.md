---
status: open
release: 0.22.0
from: a trial
---

# A stand-in for actions sent under an OAuth grant, under `dotnet levee dev` alone

Open: a provider whose actions are sent under a connection's OAuth grant can't be stood in (the Host refuses it, `Grant stood
in`), so offline development exercises none of an app's Gmail, Calendar or Drive actions: each goes to the vendor's sandbox,
an emulator, or the vendor with a developer's consent (`--real`). Asked for: a sanctioned stand-in for granted actions,
marked as one, that answers them as the vendor would under `dotnet levee dev` alone, never in a test (which fakes the wire)
or in production.

**Why:** not built yet, because a granted send is more than its answer: the store decides whether its token may be sent,
refreshes it at the vendor first, fences it by the consent it was sent under, and records who consented. A stand-in that
skips that would show a developer a send that production refuses (a consent superseded, a refresh refused), and one that
keeps it needs a stand-in grant store, a stand-in token endpoint and a consent no vendor made, each held to Development alone
by the same checks that hold stand-ins there now. The split meanwhile: Levee.Testing's faked wire covers what the product
does with each answer, and `dotnet levee dev --real <provider>` the granted calls themselves
([Providers under dev](../dev.md#providers)).
