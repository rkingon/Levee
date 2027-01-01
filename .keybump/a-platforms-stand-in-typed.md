---
bump: major
---

## Upgrading
- **A connected platform's stand-in is typed:** each member of `I<YourPlatform>ApiStandIn` for an operation `connect`
  wrote takes its input and answers its result, `StandInAnswer<InvoicesInvoiceView>? InvoicesFind(InvoicesFind input, StandInRequest request)`,
  and a subscription's answers `StandInItems<T>`. Rewrite each member a stand-in answers: the build names every one left
  in the old shape, with the member it should be (LEVEE213). `request.Body<T>()` becomes `input`,
  `StandInAnswer.Json(HttpStatusCode.OK, record)` the record itself, and `StandInAnswer.Events(...)` frames
  `StandInItems<T>.Of(items)`. An operation a stand-in leaves out needs nothing.

## Levee.Http
- **A connected platform's stand-in answers as its contract has it** ([Another Levee platform](docs/providers.md#another-levee-platform)):
  its input handed to it from where it travels (a watch's from its query), a choice's case written with what names it,
  `StandInAnswer<T>.Success(null)` a null the contract takes and `Unit.Value` the platform's JSON, apart from `null`,
  which answers nothing. A subscription answers `StandInItems<T>.Of(items)`, then its end, `.ThenFails(error)` for the
  failure it ends with, or `Vendor.Refuses(error)` before it opens; Levee writes the platform's frames.
- **`StandInAnswer<T>.Success(value)`:** an answer of a value no conversion takes, a list or a map typed as its interface.

## Levee.Analyzers
- **LEVEE213:** a stand-in's answer in another shape than the member its generated interface asks, which would compile as
  a method nothing calls ([LEVEE213](docs/rules.md#levee213-a-stand-in-answers-as-its-interface-asks)).
