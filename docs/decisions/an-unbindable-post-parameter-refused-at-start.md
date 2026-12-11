---
status: open
release: next
from: a consumer
---

# A fragment's post parameter it can't bind, refused as the web starts

Open, slotted into [0.13.0](../roadmap.md#0130): a post fragment's `[Parameter]` of a type the form can't bind (neither
text, a parsable type, a `Nullable<T>` of one, nor a list of them) refuses the web's start, naming the fragment, the
parameter and the shape it takes, as a route value it can't bind already does. 0.12.2 binds a `Nullable<T>` field, which
was skipped.

**Why:** such a parameter is never set, whatever the form posts, and nothing says so: the fragment renders as if the field
were left empty. It waits for a minor release because a web declaring one stops starting, which an app has to act on.
