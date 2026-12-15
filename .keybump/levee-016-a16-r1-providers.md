---
bump: patch
---

## Levee.Http
- **A provider's way in Development is held alike by the build and the Host's start:** a test project's provider (any
  of `UnitTest`, `PipelineTest`, `BrowserTest`, `TestSupport`) is sent to its vendor where it declares nothing and has
  no stand-in, as the build holds it to nothing; a provider declaring `DevUses.StandIn` whose every action is a
  `[Delivers]` starts, as it builds; a `Dev` none of the six name stops the registration.
- **`--record` keys a request by everything it sends but the members its record marks `[Secret]`:** two requests
  differing in a member merely named like a credential (`productKey`) are two recordings. An answer whose replaced
  secrets its action could no longer read is passed through and not kept; one past the provider's cap fails as it
  would unrecorded; a replay is traced as captured, not passed through.
- **A recorded send that fails before it leaves takes its credential off the request,** as any other send does.

## Levee.Analyzers
- **LEVEE205 refuses a `Dev` none of the six name** (`(DevUses)42`), stand-in or not.
- **LEVEE020 refuses the generated `I<YourApi>StandIn.AddStandIn` called by hand,** as it does `StandInRegistry.Add`.
- **A public provider's stand-in interface is internal where a record it names is,** so the provider builds.

## Levee.Cli
- **`dotnet levee dev --off|--real|--record|--scenario` reads declarations without their comments,** and a provider
  named by a constant (`[Provider(Names.Billing)]`) by the constant's string.
