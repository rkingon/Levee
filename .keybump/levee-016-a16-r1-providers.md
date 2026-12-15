---
bump: patch
---

## Levee.Http
- **A provider's way in Development is held alike by the build and the Host's start:** a test project's provider (any
  of `UnitTest`, `PipelineTest`, `BrowserTest`, `TestSupport`) is sent to its vendor where it declares nothing and has
  no stand-in, as the build holds it to nothing; a provider declaring `DevUses.StandIn` whose every action, its own or
  inherited, is a `[Delivers]` starts, as it builds; a `Dev` none of the six name stops the registration.
- **`--record` keys a request by what its action sends the vendor, but its credential and the members its record marks
  `[Secret]`:** its method, address, the headers it sets (`Accept-Language`), its connection, its key and its body as the
  wire wrote it (a time's offset as sent), hashed so none of it is kept. Two requests differing in a member merely named
  like a credential (`productKey`) are two recordings; one whose only change is a `[Secret]` that rotates finds the old.
- **A recorded answer is kept only where the action's own read takes it,** before and after its secrets are replaced:
  anything else (an empty body for a record, a secret its record's constructor refuses the marker of, a number named
  like a token) is passed through for the action to read as sent, the log saying why. One past the provider's cap
  fails as it would unrecorded; a replay is traced as captured, not passed through.
- **A recorded send that fails before it leaves takes its credential off the request,** as any other send does.

## Levee.Analyzers
- **LEVEE205 refuses a `Dev` none of the six name** (`(DevUses)42`), stand-in or not, and counts a provider's inherited
  actions as the Host does.
- **LEVEE020 refuses the generated `I<YourApi>StandIn.AddStandIn` called by hand,** as it does `StandInRegistry.Add`.
- **A provider's stand-in interface names only what it can:** internal where a record it names is, and an answer read
  as a record it can't name (a private nested one) taken in the wire's form, so the provider builds. An inherited
  action has its member too.

## Levee.Cli
- **`dotnet levee dev --off|--real|--record|--scenario` is held to the providers the Hosts' builds compiled,** read
  once the run has built (or from the build there is under `--no-build`): never a declaration's source text.
