---
status: built
release: 0.9.0
from: a trial
---

# Refuse a vendor key built in the handler that sends it, of the entity's id alone

Built: a send id is marked where it's carried, `[SendId]` on the parameter of the port's method, of the keyed action and
of every method between, and LEVEE130 holds what's passed to a marked parameter to a send id the method was handed: a
plain reference to its own marked parameter, or, at the two edges a send id crosses, the parameter an adapter's method
implements from a port that marks it, and a member of the handler's operation, which the operation that decided to send
made. Anything made on the way (an interpolation, a call, a local, `context.NewId()`) fails the build, and so does a
forwarded send id the method writes. LEVEE023 refuses a keyed action's key that reads no marked parameter, so the chain
holds from the operation's input to the key.

**Why:** In the alpha.5 trial one agent built `"…:{id}"` of an entity's id in an Application handler and passed it through a
port of its own to the adapter's keyed send: a key of the entity alone, made where it's sent, so a second send the app
means (the same message on a later change) would be taken as the first. LEVEE023 holds a key's language inside the typed
client, where the key is read; it can't see the handler, which is another project's code, compiled before the adapter's.
A mark on each parameter the send id passes through is read by every compilation that calls it, so each method is held
where it's compiled, and none follows a value across projects. The key of the entity alone stays right for an action
meant once per entity, ever: what the rule holds is where it's made, not of what.
