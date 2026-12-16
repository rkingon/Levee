---
bump: patch
---

## Levee.Http
- **A provider's way in Development is held alike by the build and the Host's start:** a test project's provider (any
  of `UnitTest`, `PipelineTest`, `BrowserTest`, `TestSupport`) is sent to its vendor where it declares nothing and has
  no stand-in, as the build holds it to nothing; a provider declaring `DevUses.StandIn` whose every action is a
  `[Delivers]` starts, as it builds; a `Dev` none of the six name stops the registration. A provider's actions are its own
  methods and the instance methods it inherits, as a send finds them by its method's name: never a base's static, nor an
  explicit interface implementation.
- **`--record` keys a request by the request as it was sent, never its record read again:** its method, its request
  target as resolved (the provider's base included, a tenant's endpoint as it resolves, no fragment, a credential left
  out only where it was placed), the headers its action sets (`Accept-Language`), its connection, its key and its body
  as written (a time's offset as sent) with each value its record marks `[Secret]` blanked, hashed so none of it is
  kept. Two requests differing in a member merely named like a
  credential (`productKey`), or in a query that a header's credential shares a name with, are two recordings; one whose
  only change is a `[Secret]` that rotates finds the old.
- **A recorded answer is kept from the bytes the vendor sent, held to the record its action reads:** never written again
  from the record, so no getter of its runs, and only where the action's own read takes it before and after its secrets
  are replaced. Anything else (an empty body for a record, a secret its record's constructor refuses the marker of, a
  number named like a token, a keeping that fails anyhow) is passed through for the action to read as sent, the log
  saying why. One past the provider's cap fails as it would unrecorded; a replay is traced as captured, not passed
  through. A value its record marks is its marker wherever the vendor wrote it, the whole of one a converter writes
  included (a list's element, a dictionary's value, the body itself); a value whose marks its record can't tell (a
  declared type a marked derived one stands in for, an object or a list a converter of the app's reads as it will) is
  neither kept nor shown. A dropped send's log is written from its bytes the same way, and shows "a body, not shown"
  where the record handed isn't its declared type, or holds a value its declared type can't be sure of (one whose type
  isn't sealed, a converter's included, or a member its own converter writes), so an override's mark is never missed.
- **A recorded send that fails before it leaves takes its credential off the request,** as any other send does.

## Levee.Analyzers
- **LEVEE205 refuses a `Dev` none of the six name** (`(DevUses)42`), stand-in or not, and counts a provider's actions as
  the Host does: inherited instance methods, never a base's static or an explicit interface implementation.
- **LEVEE020 refuses the generated `I<YourApi>StandIn.AddStandIn` called by hand,** as it does `StandInRegistry.Add`.
- **A provider's stand-in interface names only what it can:** internal where a record it names is, an answer read as a
  record it can't name (a private nested one, a file-local one, or one nested in a type constructed of either) taken in
  the wire's form, and none for a provider it can't name, so the provider builds. An inherited action has its member too.

## Levee.Cli
- **`dotnet levee dev --off|--real|--record|--scenario` is held to the providers the Hosts' builds compiled,** read
  once the run has built (or from the build there is under `--no-build`): never a declaration's source text.
- **`dotnet levee diagram` lists a provider's inherited actions,** as its sends find them, and says `captured` for a
  provider declaring a stand-in whose every action is a delivery, as Development answers it.
