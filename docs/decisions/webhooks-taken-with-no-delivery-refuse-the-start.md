---
status: built
release: 0.17.0
from: a trial
---

# An app that takes IWebhooks and declares no delivery refuses to start

Built: where Levee.Webhooks is composed, what the app registers takes `IWebhooks`, and no delivery operation is declared
(`o.Webhooks(w => w.Deliver(...))` left out), the Host refuses to start, naming what takes it, with the Fix that declares
the delivery operation. What takes it is the build's own verdict, LEVEE235's: the generator's
`[assembly: LeveeTakes(typeof(IWebhooks), ...)]` on each assembly of what the Host registered, read at start. An app
composing the module with nothing taking the port starts, and the first subscription without a delivery is still refused
as it's asked, for what no generated mark names.

**Why:** a trial referenced Levee.Webhooks, left out `o.Webhooks(...)`, built and started, and its first `hooks.subscribe`
answered a 500 whose Fix was only in the log. The delivery is declared where the app composes, once for every process, so
a Host that takes `IWebhooks` without it is one whose composition left it out.

**Supersedes** the "Not taken" of [outbound webhooks](outbound-webhooks-a-module-of-levees-own.md) and
[a module left out](a-module-left-out-fails-the-build.md) for this case: refusing it as it's asked was a 500 to the
caller, and the build's mark makes a start check as exact as the build's.

**Not taken:** a build rule (the options call is where the app composes, a project the handlers' build doesn't see);
refusing every composition without a delivery (a reference with nothing taking the port subscribes nothing).
