---
status: open
release: 0.17.1
from: a trial
---

# A provider whose sends are all captured, its key asked for in Development

Open: a provider whose every action is a delivery (`[Delivers]`) is answered in Development at the transport's edge and
never sent, yet the Host's start still asks for its settings record's `[Secret]` key, so a developer without the
vendor's account sets one of their own to start ([what to set today](../dev.md#inbox)).

Not built in 0.17.1: what Levee sees of a settings record is the provider registered over it
(`AddLeveeProvider<TApi, TSettings>`), not every consumer of its secrets. A record can also hold a webhook's signing
secret, where a value Levee stood in would verify a forged delivery, and a key handler can be added to a provider
registered without it, where the value would reach a vendor. Excusing a key needs a shape that ties the key to the
provider whose sends are captured, so only that provider's sends carry it: a 0.18 design.

**Why:** a mail provider is often an app's first, and its key is the one thing a developer doesn't have on day one; but
a key not asked for is a guarantee about every place the key goes, and today's shapes can't prove one.
