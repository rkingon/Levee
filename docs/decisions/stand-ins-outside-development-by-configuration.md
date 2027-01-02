---
status: built
release: 0.36.0
from: the maintainer
---

# Stand-ins outside Development, by configuration

**Built.** In an environment that's neither Development nor Production (a staging, a sandbox, whatever the app names
it), each provider's way is its configuration's:

- `Levee:Providers:<name>:Uses`, one of `StandIn`, `Real`, `Off` or `Drop`;
- optionally `Levee:Providers:<name>:Scenario`, a scenario its stand-in declares.

Unset is `Real`, so an app that configures nothing changes nothing, and each provider chooses on its own: stand-ins for
some and real staging APIs for others.

A provider Levee answers itself there behaves as in Development: its key is never read, no token is fetched for it, and a
delivery it declares is captured, never sent. Its log line names the provider and the action alone, as a dropped send's
does there: no body, no recipient, no path. A staging log is shared, and the vendor's record marks nothing secret or
personal for a mask to leave out (the pre-release trial logged a sign-in code and its address that way). A person signs
in there by a code a stand-in answers fixed, a vendor-checked code's, never one read from the log. Each attempt Levee
answers says what answered it, and the Host's start names every provider Levee answers and how.

The start is refused, with a `Fix:`, when:

- a configured name is no provider the Host registers;
- a way is none of the four;
- a scenario isn't declared, or is set without `StandIn`;
- a stood-in provider has no stand-in (a delivery-only provider needs none);
- a dropped provider has an action that answers something (as LEVEE206 holds a declared `Drop`);
- one section names two providers whose names differ only by case;
- a credential value is configured in a source Levee registered for a provider Levee answers itself: its key record, a
  keyed client's members, or the members a projected client reads, fallbacks included. A projection whose members
  can't be told (a constant, a value changed) is refused with the keyed overload as its fix. The registration itself is never refused.

Production refuses any `Uses` but `Real`, and any `Scenario`, and never reads the setting. These refusals, Production's
first, come before the settings' own check, since which keys are needed rests on the ways: a mistyped way, or a staging's
settings copied into Production, is named as itself, never as a key left unset.

Development is unchanged: each provider's `Dev =` and `dotnet levee dev`'s flags decide there. Dev sign-in, the dev
provider page, `LEVEE_DEV_PROVIDERS` and recordings stay Development's alone.

**Why:** a team wants a functional staging on AWS where some vendors are stood in (no sandbox account, a cost per call, a
flow to test at will) and others reach their real staging APIs, with no code of the app's asking which environment it's
in. The shortest path is the stand-ins the app already declares, chosen per provider where the deployment is configured.

- **Configuration, not an environment name:** an app's staging is whatever it names it, and the choice is per provider.
- **Production refuses:** a setting copied into Production stops the rollout rather than standing in a vendor.
- **Credentials by registered source alone:** a key the app reads through its own settings is one Levee can't say belongs
  to the provider.

**Not taken / later:**

- the setting honored in Development;
- switching a scenario while a Host runs;
- test people;
- the dev toolbar;
- a deployed collector, with codes and traces in staging;
- resetting a stand-in's state.
