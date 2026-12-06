---
status: open
release: 0.8.0
from: a trial
---

# Refuse a vendor key built in the handler that sends it, of the entity's id alone

Slotted into 0.9.0, among the gaps a trial found: a rule in two halves, each sound in its own compilation: the adapter's, that
the port parameter a key flows from is marked as a send id on the port; Application's, that an argument to a marked
parameter is a member of the operation's input, never built in the handler. Until then the docs carry it: a send id is
made once, by the operation that decides to send, and carried in the input of the job that sends, through the port, into
the adapter's `WithIdempotencyKey`.

**Why:** In the alpha.5 trial one agent built `"…:{id}"` of an entity's id in an Application handler and passed it through a
port of its own to the adapter's keyed send: a key of the entity alone, made where it's sent, so a second send the app
means (the same message on a later change) would be taken as the first. LEVEE023 holds a key's language inside the typed
client, where the key is read; it can't see the handler, which is another project's code, compiled before the adapter's.
Docs' own example built its key so (`NotifyFollowers`), and now takes it from its job's input. A rule could hold it in two
halves, each sound in its own compilation: the adapter's, that the port parameter a key flows from is marked as a send id
on the port; Application's, that an argument to a marked parameter is a member of the operation's input, never built in
the handler. The key of the entity alone stays right for an action meant once per entity, ever: what the rule would hold
is where it's made, not of what.
