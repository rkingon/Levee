---
bump: minor
---

## Upgrading
- **A captured provider's key needn't be set in Development any more** ([a captured provider's key in development](docs/decisions/a-captured-providers-key-in-development.md)).
  Nothing an app wrote changes meaning; to stop asking a developer for a key Development never sends, split it out of the
  provider's settings record and send it from the registration. Before:
  `[Settings("AcmeMail")] internal sealed partial record AcmeMailSettings(Uri Url, [property: Secret] string Key);` with
  `.AddHttpMessageHandler<AcmeMailAuth>()` (a `DelegatingHandler` taking `AcmeMailSettings`). After:
  `[Settings("AcmeMail")] internal sealed record AcmeMailSettings(Uri Url);` beside
  `[Settings("AcmeMail", KeyOf = typeof(AcmeMailApi))] internal sealed partial record AcmeMailKey([property: Secret] string Key);`,
  registered `services.AddLeveeProvider<AcmeMailApi, AcmeMailSettings>(s => s.Url).AddLeveeKey(ProviderKey.Bearer<AcmeMailKey>(key => key.Key))`
  (`Header`, `Headers`, `Basic` or `Query` where the vendor reads it there), and the handler deleted. The key keeps its
  configuration key (`AcmeMail:Key`, `AcmeMail__Key`): a deployment sets nothing new. A client-credentials client kept
  as a key is `AddLeveeClientCredentials<AcmeSettings, AcmeClient>(s => s.TokenUrl, c => c.ClientId, c => c.Secret)`.
- **Development has no client-credentials token for a provider it answers itself** (a stand-in, `Off`, `Drop`, a
  delivery captured): no exchange is made, not even with Levee's former in-process token stand-in, and the provider's
  transport refuses every send. A stand-in never saw a credential, so no app code reads the difference.
- **Where a send may reach the vendor the key is asked for as the Host starts:** any environment but Development,
  `--real`, `--record` (placed on a request nothing was saved for, never on a replay), `Sandbox`, `Local`, `Real`, and a
  test that fakes the provider's wire (`AddLeveeVendorWire`), whose configuration now sets the key, as the Examples'
  tests set `AcmeMail:Key`.

## Levee
- **`[Settings(..., KeyOf = typeof(TheProvider))]`:** a provider's key record, under the provider's section; the
  container refuses it to anything that takes it, and the start asks for it only where its provider's sends may reach the
  vendor. A start refused for an unset secret, where Development answers a provider itself, says how to split its key out.

## Levee.Http
- **`AddLeveeKey(ProviderKey)`:** the provider's own key, `ProviderKey.Bearer`, `Header`, `Headers`, `Basic` or `Query`
  over members of its key record, read by Levee from the record's bound values and put on each attempt that reaches the
  vendor, to the registration's own address, after every handler, and taken off again; a send with its own credential
  carries that instead, and one already carrying the key's header is refused.
- **`AddLeveeClientCredentials<TSettings, TKey>(tokenEndpoint, clientId, secret)`:** a client kept as the provider's key,
  read only as an exchange starts; its token endpoint's client takes no handler of the app's.
- **A provider Development answers itself is never connected:** its transport refuses whatever would reach it.

## Levee.Analyzers
- **LEVEE270, a provider's key is read by its registration alone:** a constructor's parameter or a service lookup of a
  `KeyOf` record. LEVEE120 lets a `KeyOf` record share its provider's section, no key both records'.

## Levee.Cli
- **`dotnet levee generate adapter`** scaffolds the address record, the provider's key record and `AddLeveeKey` in place
  of a key handler.

## Docs
- **[Vendor calls](docs/providers.md#its-settings)** and **[Inbox](docs/dev.md#inbox):** the provider's key as a record
  of its own, what Development asks for and what it never does.
