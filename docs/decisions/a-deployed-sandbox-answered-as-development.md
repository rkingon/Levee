---
status: built
release: next
from: the maintainer
---

# A deployed sandbox, answered as in Development

**Built.** An app that composes `Levee.Sandbox` and runs its Hosts in the environment named `Sandbox` gets a deployed
sandbox. There, providers are answered as in Development: a stand-in, `Off` or `Drop`, or `Sandbox` and `Local` at what the
sandbox's settings name. Every delivery is captured and never sent, whatever its provider's way. The sandbox is never
Development: no dev exception page, Development sign-in or dev provider page, and no run's choices (`LEVEE_DEV_PROVIDERS`,
`LEVEE_DEV_RECORDINGS`). It refuses to start when:

- a provider reaches the real vendor (`DevUses.Real`, refused on each call too, for a Host built and never started);
- a credential value is configured in a source Levee registered for a provider it stands in for or captures (its key
  record, a keyed client's members, the members a projected client reads).

The registration itself is never refused.

What the stand-ins read lives behind one internal store: each provider's scenario and generation, each test person's
state, and the sandbox's captured deliveries. It has two homes:

- **The sandbox's database,** in the module's own schema. The Tool installs it, the runtime role reaches it through
  security-definer functions alone, and the jobs' sweep removes captured deliveries after a week.
- **Under `dotnet levee dev`, the collector,** which each Host pulls over its own credential with a second's cache, so a
  worker Host and one `dotnet watch` restarted see the current state with no fan-out.

A stood-in provider's kept answer is keyed by its generation, read uncached at each lookup, so a reset is asked of the
stand-in again on the next read from any Host. Only a control moves the generation: a reset, in the operation that made
it. A stand-in's keep of a person's state holds only under the generation it read, so a keep read before a reset never
lands after it.

**Why:** a team wants to try the product on a real deployment (a reviewer, a partner's QA, a demo) against the same stand-ins,
scenarios and test people as on a laptop, where nothing reaches a vendor and no real credential sits. Stand-ins answered
only in Development, deliveries went to a local collector, and a deployed Host reached every vendor.

- **A package, not an option.** Composing one is a declaration every Host and job Host of the composition shares, so no
  worker Host can be left outside the sandbox. Its schema installs with the app's other modules, and an app with no
  sandbox has no upgrade step.
- **A fixed environment name, as Development's is.** A Host in `Sandbox` without the package stays an ordinary
  environment, so an app already using that name isn't changed.
- **Credentials by registered source alone.** A key the app reads through its own settings beside an address is one Levee
  can't say belongs to the provider. Because C′ refuses any captured provider's credential, a provider whose reads reach
  an emulator and which also declares a delivery has no key in the sandbox: its reads go without one.
- **Staff-only access is the app's access policy's.** The sandbox's controls (a scenario's switch, a person's reset, a
  code's reveal) are operations the pipeline authorizes on a real request, never a Levee login or an access word on a
  bare endpoint.

Still to build on it: test people, switching a scenario while a Host runs, the control surface, and Levee.Web's dev
toolbar.
