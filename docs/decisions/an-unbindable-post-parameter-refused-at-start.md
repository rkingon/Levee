---
status: built
release: 0.13.0
from: a consumer
---

# A fragment's post parameter it can't bind, refused as the web starts

Built: a post fragment's `[Parameter]`, its own or a base's, that its route doesn't bind and no form field can (neither
text, a type that parses, a `Nullable<T>` of one, nor a `T[]`, `IReadOnlyList<T>`, `IReadOnlyCollection<T>` or
`IEnumerable<T>` of one) refuses the web's start, naming the fragment, the parameter, its type and the shapes it takes, as
a route value it can't bind already does. The build refuses it first
([LEVEE158](../rules.md#levee158-a-post-fragments-parameters-are-its-forms-fields)), against the same parameters, the
start backing it for a fragment the build didn't read.

**Why:** such a parameter is never set, whatever the form posts, and nothing said so: the fragment rendered as if the
field were left empty. It waited for a minor release because a web declaring one stops starting, which an app has to act
on.
