---
status: built
release: 0.18.0
from: a trial
---

# A provider whose sends are all captured, its key asked for in Development

Built: a provider's own key is a record of its own, marked whose it is, `[Settings("AcmeMail", KeyOf =
typeof(AcmeMailApi))]`, under the provider's section so the key keeps its place (`AcmeMail:Key`), and sent by the
provider's registration, `.AddLeveeKey(ProviderKey.Bearer<AcmeMailKey>(key => key.Key))` (`Header`, `Headers`, `Basic`,
`Query`), or for a client it exchanges, `AddLeveeClientCredentials<TSettings, TKey>(s => s.TokenUrl, c => c.ClientId, c =>
c.Secret)`. Where Development answers every send of the provider itself (a delivery captured, a stand-in, `Off`, `Drop`)
the record is neither bound nor asked for as the Host starts, no client-credentials token is had, and the provider's
transport refuses every send, never connected. Where a send may reach the vendor (`--real`, `--record`, `Sandbox`,
`Local`, `Real`, a faked wire in a test, any environment but Development) the key is asked for as the Host starts and put
on each send that reaches the wire, and on a `--record` replay never.

What makes the key provably the provider's alone:

- **No code of the app's holds it.** The container refuses the record to anything that takes it, and the build refuses a
  constructor's parameter or a service lookup of it ([LEVEE270](../rules.md#levee270-a-providers-key-is-read-by-its-registration-alone)).
  Levee reads the members `ProviderKey` names from the values the record was bound with, never by making the record, so
  no initializer or getter of the app's runs with the key; `AddLeveeClientCredentials<TSettings>`'s function of the app's
  isn't handed one, and the token endpoint of a keyed client takes no handler of the app's.
- **It goes to that provider's wire alone.** It's read and put on as the attempt leaves, after every hold and every
  handler, taken off again before control returns, only on a send Development hands to the wire, to the address the
  registration made alone, and never where the send carries a credential of its own.
- **One provider's.** The record names its provider, and a registration of another refuses it.

A webhook's signing secret, or any secret in a record of the app's other settings, isn't a provider's key: it's asked for
as ever. Where Development answers a provider itself and an unset secret could be its key, the start's message says how
to split the key into the provider's record.

What's Levee's to say is what Levee holds and sends for the provider. An exchange of the app's
(`WithCredential(exchange)`) or a handler that sends through another provider is that provider's send, answered as its
own `Dev =` says; a `--record` run has a client-credentials token as the vendor would, a replay still sending nothing
else.

**Why:** a mail provider is often an app's first, and its key is the one thing a developer doesn't have on day one; a key
not asked for is a guarantee about every place the key goes, so the shape is one Levee can prove: the key read by Levee
alone, for the one provider's sends that reach its vendor.
