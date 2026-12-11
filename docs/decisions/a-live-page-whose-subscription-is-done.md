---
status: built
release: 0.12.2
from: a consumer
---

# A live page whose subscription ended on its own, opened again and again

Built: a subscription's handler that ends its stream (an import's progress, done) is said on the wire. The Host's stream
ends with a `completed` event, never sent for a failure or while the host stops, since a stopping host ends the watches
a handler reads. `LeveeClient` reads it as the stream's end. A live page's stream sends what changed before it, then
`levee/completed`, and the runtime closes the stream on it, with no reload and nothing shown. Done before it ever
followed (what the page waited on finished as it opened), the page is still brought to what is, once, before it closes. A stream that ends any other
way is opened again as before: one that just stopped, a failure that may pass, a push due past the session's token, a
recheck the browser hasn't answered. A recheck still asked outranks it, and a refusal ends it as `levee:closed` does.
Answered with someone else, or no one, as its last push renders, none of it is sent: the stream closes as any caller
changed does, outranking a refusal of the render too. The event's name is one an `SseEvent` can't take, so no app's own
event closes a stream.

**Why:** a stream that ends with no last event is one the browser opens again, which is right for one that broke off and
wrong for one that's done: the page reopened it after every retry interval, for good, and `levee:closed` would have shown a
failure. Only the platform knows the handler ended, and a stream that just closed reads the same to the client, so the
Host says it.
