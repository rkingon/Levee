---
status: built
release: 0.0.1-alpha.6
from: a trial
---

# A live page with no complete example to adapt

Built: `dotnet levee generate live <Page> --from <Subscription>` writes a live page into a web whole, building clean and
tested: a list fragment loading the list operation that takes what the subscription takes, the page's stream pushing it
on each change (`LiveEvent.Push`, a burst one push, the opening skipped), the page rendering it first inside
`<HxRegion Push>` inside `<HxLive>`, and a test of the first paint and a push against the stubbed platform. The
subscription's positional members are the page's route. `generate web` no longer writes a live page of its own; its
"Next:" names `generate live`, as `generate operation --subscription`'s does beside a web.

**Why:** a trial held write, signal, subscription, push, fragment and morph in its head with no complete example to
adapt: `new --web` writes webs before any subscription exists, so `generate web`'s live page never appeared, and when it
did it was a feed of the subscription's items, a second shape beside the docs' pushed list. One template, written when
the subscription is, is the shape every app converges on.

**The list is an operation, refused when missing.** The first paint and every push load the same read, as the page's
caller; generating against the subscription's own opening read would open a stream per render and be a second shape of
the same page. With none, the refusal is the `generate operation` command that writes it (or, for members it can't
write, the record to declare). A subscription taking more than a route carries (a filter) is refused too: its page
follows a signal (`LiveEvent.Changed`, `Live="@..."`), written by hand.
