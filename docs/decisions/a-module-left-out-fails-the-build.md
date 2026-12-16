---
status: built
release: 0.17.0
from: a trial
---

# A module of Levee's own left out fails the build, by what it provides

Built: what a module of Levee's own provides, used where no module composed provides it, fails the build with LEVEE235,
whose Fix names the package to reference. One shape for every module, found by the port, never the module's name:

- Core marks each port a module provides with the package that provides it (`IWebhooks`, `IApiKeys`, `IRegisteredClients`,
  `IInboundDeliveries`, `IPlans`, `IInvitations`, `IStaff`), and `LeveeOptions` each module's options method and its
  package (`Webhooks`, `Events`, `Invitations`, `Staff`); a test holds both to what each module's package declares.
- Each project's generator publishes the ports what it registers takes (`[assembly: LeveeTakes(...)]`: handlers,
  processes, helpers, checks, grants, adapters no setting chooses, by their public constructors); the composition root
  reads its own and its references' and refuses a port no composed module `Provides`. Published, so a root sees a
  project's internal handlers through its reference assembly.
- An options call on `LeveeOptions` that doesn't bind, naming a module's method whose package isn't referenced, gets
  LEVEE235 beside the compiler's CS1061, which names no package.
- Every port has its stand-in beside it in `Levee`, refusing each call with the package that composes it: `IApiKeys` and
  `IRegisteredClients` gained theirs (`UncomposedApiKeys`, `UncomposedRegisteredClients`), registered by core with
  `TryAdd` and replaced by Levee.ApiAccess, as every module's.

With them, LEVEE216: a handler of an operation reaching every holder's rows (`Holders = Holders.Any`) handing a credential
it read from a row (directly, through a local only its declaration sets, or a pattern's variable matching a member) to a
port (`[Port]`, which an adapter serves), to `ProviderCredential` or to `ICredentialHandover` fails the build. Levee refused the send as it
ran, a 500 to the client. And LEVEE023 no longer adds "puts an idempotency key on a request it doesn't send there" where
the send didn't bind (CS0411).

**Why:** the trial left Levee.Webhooks out of an app whose handlers took `IWebhooks`: it built and started, and its first
call answered a 500 whose Fix was only in the log. Left out, Levee.ApiAccess gave a container's "Unable to resolve
service" and nothing named the package. Plans and Invitations already refused, each its own way; a module added next
would have had none.

**Not taken:** a start check per port (the build sees every registered part that takes one, and the stand-in covers
the rest); a walk of a referenced assembly's types from the root (its reference assembly leaves internal handlers out
unless it names a friend); a start check for an adapter a setting chooses (it would need a generated registration per
chosen adapter, for a shape no app has; its port's stand-in names the package at its first call); tracing a credential
into the adapter that opens it (another project, which the Application's build doesn't see), so LEVEE216 reads a `[Port]` as
what opens the credential it's handed (an adapter's, the conventional shape; an interface that isn't a port passes), and the run time still refuses what the build can't
follow (a whole row handed to a port); a refusal where the module is referenced and its options call left out
(Levee.Webhooks already refuses the first subscription with `o.Webhooks(...)` named, and, superseded where what the app
registers takes `IWebhooks`, [the start](webhooks-taken-with-no-delivery-refuse-the-start.md); a composed Events with no
drain has nothing to drain).
