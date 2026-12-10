---
status: built
release: 0.12.1
from: a trial
---

# An upgrade written as the steps every app runs, in order, not a list of notes

Built: [Deploying](../deploying.md#upgrading) gives the order every upgrade takes (the tool and the packages to one
version, clearing NuGet's cached list where `NU1102` names the release before; the build; the release's migration; the
Tool as the owner, its grants and sign-in's store, before any Host rolls; then the Hosts), then what each release adds:
from 0.11.0 to 0.12, one migration upgrading Levee's schema and then holding the aggregates again; from 0.12.0 to 0.12.1,
none. A release's **Upgrading** notes stay what the app has to do, and link it.

**Why:** the notes repeated the schema upgrade in four items, mixed what every app runs with what one app declares, and
never said to move the tool and the packages, so the order was worked out by trying.
