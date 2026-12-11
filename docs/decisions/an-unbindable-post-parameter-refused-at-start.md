---
status: open
release: next
from: a consumer
---

# A fragment's post parameter it can't bind, refused as the web starts

Open, slotted into [0.13.0](../roadmap.md#0130): a post fragment's `[Parameter]` of a type the form can't bind (neither
text nor a parsable type, a `Nullable<T>` of one once 0.12.2 binds it, nor an array, `IReadOnlyList<T>`,
`IReadOnlyCollection<T>` or `IEnumerable<T>` of one) refuses the web's start, naming the fragment, the parameter and the
shapes it takes, as a route value it can't bind already does.

**Why:** such a parameter is never set, whatever the form posts, and nothing says so: the fragment renders as if the field
were left empty. It waits for a minor release because a web declaring one stops starting, which an app has to act on.
