---
status: built
release: 0.17.0
from: an audit
---

# A module is found by the port it provides, and its refusals stand beside that port

Built: `[assembly: LeveeModule(...)]` declares the ports of Levee's core a module provides (`Provides = [typeof(IInvitations)]`),
read by the generator from metadata and by the runtime through the composed modules. Every check that needs a module
composed asks for a provider, never a name: an invited join (LEVEE235 at build, the dispatcher as it runs), an operation
behind a flag or a plan's limit without plans, credential leads without API access. Where a port's module isn't composed,
its refusal is one class beside the port in `Levee`, `Uncomposed<Port>` (invitations, webhooks, staff, plans), carrying its
own message; core registers it with `TryAdd` and the module replaces it, in either order. What only a module raises (its
delivery, key ring and trigger checks, staff's text, a drain's checks and lag) moved into the module; error codes and
app-facing types stay in `Levee`. A person's pending invitations are read through one fixed-shape function the module
installs (`levee_invitation_standing(text[])`, invitations' schema 2), stable so it reads the calling statement's snapshot,
its parent arm only where the caller may read parent memberships; core owns the statement, its projection and its binding.
`IQuotaLimits` sits with quota charging. Levee.Http no longer lets Webhooks see its internals.

**Why:** a name is a spelling two places must agree on, and a module of another name providing the same port was refused
while one of the same name that provided nothing passed. The standing contract handed core SQL text whose column order
nothing checked. Checks only a module raises read as core's contract while living in core. A test supplied the very
registration it claimed to prove order-independent.

**Not taken:** a generated proxy for each refusal (a typed class keeps each method's own message and its scoped lifetime);
moving each refusal's registration with its class (bare `AddLevee` would resolve differently); a typed EF query contract
for standing (a fixed-shape function is checked where it's installed and read by name and column); a LEVEE rule for module
reach (only Levee's own friends can write it, and an app can't compile it).
