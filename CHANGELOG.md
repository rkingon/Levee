# Changelog

## 0.36.0 (2027-01-01)

Stand-ins past the laptop. A staging or sandbox environment can answer any provider from its stand-in, one by one in its settings, so it runs with no vendor credentials and texts no one, while providers left real reach their staging APIs; Production refuses it. And a connected Levee platform's stand-in is typed by its contract, so one that drifts from the platform fails the build after the next `connect`.

**Upgrading:**

- **A connected platform's stand-in is typed:** each member of `I<YourPlatform>ApiStandIn` for an operation `connect`
  wrote takes its input and answers its result, `StandInAnswer<InvoicesInvoiceView>? InvoicesFind(InvoicesFind input, StandInRequest request)`,
  and a subscription's answers `StandInItems<T>`. Rewrite each member a stand-in answers: the build names every one left
  in the old shape, with the member it should be (LEVEE213). `request.Body<T>()` becomes `input`,
  `StandInAnswer.Json(HttpStatusCode.OK, record)` the record itself, and `StandInAnswer.Events(...)` frames
  `StandInItems<T>.Of(items)`. An operation a stand-in leaves out needs nothing.

### Levee.Http
- **A connected platform's stand-in answers as its contract has it** ([Another Levee platform](https://github.com/rkingon/Levee/blob/main/docs/providers.md#another-levee-platform)):
  its input handed to it from where it travels (a watch's from its query), a choice's case written with what names it,
  `StandInAnswer<T>.Success(null)` a null the contract takes and `Unit.Value` the platform's JSON, apart from `null`,
  which answers nothing. A subscription answers `StandInItems<T>.Of(items)`, then its end, `.ThenFails(error)` for the
  failure it ends with, or `Vendor.Refuses(error)` before it opens; Levee writes the platform's frames.
- **`StandInAnswer<T>.Success(value)`:** an answer of a value no conversion takes, a list or a map typed as its interface.
- **Stand-ins outside Development, by configuration** ([outside Development, by configuration](https://github.com/rkingon/Levee/blob/main/docs/providers.md#outside-development-by-configuration),
  [why](https://github.com/rkingon/Levee/blob/main/docs/decisions/stand-ins-outside-development-by-configuration.md)):
  - In any environment that's neither Development nor Production, each provider's `Levee:Providers:<name>:Uses` (`StandIn`,
    `Real`, `Off` or `Drop`) and optional `Scenario` decide what its sends reach. Unset is `Real`, so nothing changes for
    an app that configures nothing.
  - A provider Levee answers itself there reads no key and fetches no token. Its deliveries are captured, never sent, and
    logged by provider and action alone, with no body, recipient or path, so no code or address reaches a shared log. A
    person signs in there by a code a stand-in answers fixed, a vendor-checked code's, never from the log.
  - Each attempt Levee answers says so in its line, `answered 200 (33 bytes) by its stand-in's scenario 'rate_limited'`,
    and the Host's start logs one line naming each provider Levee answers itself and how.
  - An unknown provider, way or scenario, a scenario without `StandIn`, a stand-in missing (a delivery-only provider needs
    none), `Drop` for a provider whose action answers something, or a credential configured for a provider Levee answers
    itself refuses the start. The registration itself is never refused.
- **Production refuses a provider configured other than `Real`,** or with a `Scenario`, naming each on its own line. It
  and a configured way refused come before the settings' own check, so neither is reported as a key left unset.

### Levee.Analyzers
- **LEVEE213:** a stand-in's answer in another shape than the member its generated interface asks, which would compile as
  a method nothing calls ([LEVEE213](https://github.com/rkingon/Levee/blob/main/docs/rules.md#levee213-a-stand-in-answers-as-its-interface-asks)).

### Docs
- **Open: a platform's examples, carried by `connect`** for its consumers' stand-ins, so apps standing in one platform
  answer from its data rather than each writing their own; waits for a second consumer
  ([why](https://github.com/rkingon/Levee/blob/main/docs/decisions/a-platforms-examples-carried-by-connect.md)).

## 0.35.1 (2027-01-01)

A fix and a shape. A connected platform's fault partway through a subscription is transient, as it is on a call, where it had been an unexpected response never worth another try. And an app people sign in to with no organizations has its conventional shape: each person a tenant of one, keyed by their subject, which the access policy grants to them alone.

### Levee.Http
- **A connected platform's own fault partway through a subscription is `provider.unavailable`,** transient, and its rate limit
  `provider.rate_limited`, as either is on a call. Each reached the adapter as the platform's own code, which `MapRefusals`
  made `provider.unexpected_response`, never worth another try.

### Docs
- **An app people sign in to with no organizations** has its shape in the guide and the brief: each person a tenant of one,
  keyed by their subject, which the access policy grants to them alone
  ([An account of each person's own](https://github.com/rkingon/Levee/blob/main/docs/security.md#an-account-of-each-persons-own)).
