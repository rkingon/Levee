---
status: open
release: next
from: the maintainer
---

# A module of the app's own: its operations, tables, grants, checks and shape, composed as one

Open, slotted into [0.14.0](../roadmap.md#0140): a part of an app (billing, onboarding, a tenant's settings) built as a
module of its own projects, composed into the app by one conventional call, keeping every guarantee Levee gives the
app's own code, so what Levee doesn't first-party an app builds without waiting for it.

What already holds, so isn't this decision's: a Composition composes operations from several Contracts and Application
projects into one catalog, and `AddLeveePart` adds a part beside it; Levee's rules judge a module's projects as they do
the app's, each project under its role (LEVEE001), and a module's four projects (Contracts, Domain, Application,
Adapters) build with no rule refusing the shape; its ports and adapters bind as any app's; an `IAdmission` of the
module's is asked beside the app's, in registration order until one refuses; access words several Contracts projects share are described once
(LEVEE154).

What's missing, and this decision opens. A trial built a module of its own app (a tenant's single sign-on, four
projects composed by the app's Composition) and hit each of these; where the workaround is named, it's what an app
writes today:
- **Its tables:** the product's data is one context (`AddLeveePostgres<TContext>`; another beside it is refused, a
  library's own store apart, [Postgres](../postgres.md)), and the app's Adapters may not reference the module's
  (LEVEE002), so the app's context can't map the module's records, and the module's repositories can't take the app's
  context as a `DbContext` (the start refuses a second context's registration). `HoldAggregates` builds its model from
  a design-time factory in the context's own assembly, else the bare context, so it missed a model customized from
  elsewhere. The trial replaced EF's model customizer (one per app, so a second module can't add its own), gave the
  module a holder for the app's context, ran `LeveeSchema.HoldAggregates` from the Tool and the fixture by hand, and
  wrote the module's isolation into the app's migration. A module's model and isolation declared in its Adapters,
  applied by the app's context, its design-time model, `HoldAggregates` and its migrations in one conventional step.
- **A web sending its operations:** built. A web that runs is generated `LeveeWebCatalog.Catalog` (`using
  Levee.Generated;`): the public operations of every Contracts project it references, the app's and each module's,
  composed from the catalog each already publishes, so one `AddLeveeClient(LeveeWebCatalog.Catalog, ...)` sends both, and
  an operation two of them name fails the web's build (LEVEE103). A client given one Contracts project's catalog where
  the web references several is refused (LEVEE188); a shared Web project, which can't know its webs, has none, and takes
  the catalog from each. `generate web` registers it ([Webs](../web.md#a-modules-operations)).
- **Its Host-side part:** a module's sign-in pages, callbacks and middleware have no project role: a Host may not
  reference another Host, so they live in the app's Host and don't move with the module. A Host part a module ships and
  the Host maps, so neither Composition nor the Tool references what only a Host may.
- **Its access policy's grants:** an app has one `IAccessPolicy`, so a module can't say what its operations need; the
  app rewrites its policy for each module. A module's grants composed into the app's policy, the app still deciding.
- **Its start checks: built.** A module's check, or the app's, is an `IStartCheck` answering a `StartProblem(wrong,
  fix)` for each problem, both required, so it's said as Levee's are, `<what's wrong> Fix: <what to write>`, and none
  goes out without its fix. It's registered as any service and run by the start-check runner `AddLeveePostgres`
  installs, after Levee's gating checks, in the same refusal as the rest ([Deploying](../deploying.md#a-start-check-of-the-apps-own)).
  Levee's own checks keep their internal hook.
- **Its shape for agents: built.** `[Brief]` is public, and `dotnet levee brief`, run in an app, reads it from every
  project and package the app's Hosts build with, listing the app's shapes beside Levee's under the same needs, each
  marked with its project, its doc a file in the app; a Host that doesn't build is named with its fix
  ([Quickstart](../quickstart.md#the-brief)).
- **The call that composes it:** one conventional entry point a module ships (its operations, adapters, policy grants,
  model, checks; its Host part mapped by the Host), so composing one is a line, written the same way in every app.

Each rule the trial ran into (LEVEE002, 012, 014, 018, 020) refuses what it should on its own; together they leave a
module no sanctioned way through, so each contract opened here is one those rules then accept, not an exception to them.
A module's sign-in needs seams of Levee.Identity's own, decided apart: [schemes an app supplies as it
runs](an-apps-external-schemes-supplied-as-it-runs.md), [an address routed to its sign-in
method](an-address-routed-to-its-sign-in-method.md) and [a first sign-in by a login the app
provisions](a-first-sign-in-by-a-login-the-app-provisions.md).

Not yet: a module in a package of its own repository (third parties, Levee's own deeper areas such as a tenant's
settings or single sign-on a tenant brings). It needs what this decision opens plus a contract stable across Levee's
versions, so it waits for a module of the app's own to show what that contract is. Built against a real module, so each
contract opened is one a module needed.

**Why:** where Levee didn't reach, a consumer waited for a release (verified addresses, a sign-in hint, a Tool's
persona), or wrote around it. A module built from Levee's own primitives holds Levee's guarantees, so the way not to get
stuck is a module's conventional shape, not a hook into the pipeline that every guarantee would have to trust.
