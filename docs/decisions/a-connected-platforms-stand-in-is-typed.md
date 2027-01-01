---
status: built
release: 0.36.0
from: a consumer
---

# A connected platform's stand-in, typed as its contract

Built: for an operation of another Levee platform's that `connect` wrote, the stand-in's generated member takes the
operation's input and answers its result, `StandInAnswer<InvoicesInvoiceView>? InvoicesFind(InvoicesFind input, StandInRequest request)`,
the generated dispatch reading the input from where it travels (a call's body, a watch's `input` query). A subscription's
member answers `StandInItems<T>`: its items, then its end or the failure it ends with, which Levee writes in the platform's
own frames, or its refusal before it opens. A typed answer tells apart what the platform's reader does: nothing (`null`),
a null its contract takes (`Success(null)`) and `Unit`, the platform's JSON. An answer left in another shape than its
member, the old untyped one or one a rerun of `connect` changed a type under, fails the build (LEVEE213), since a
platform's members answer nothing unless written and the method would compile as one nothing calls. An action the app
wrote on the client itself keeps the wire's form, as a vendor's does
([Another Levee platform](../providers.md#another-levee-platform)).

**Why:** an app calling another Levee platform stood it in with untyped members, picking `request.Body<TInput>()` and
`StandInAnswer.Json(OK, record)` by hand, so a wrong record compiled and a choice's case passed as its own type lost what
names it; a subscription had to be answered in Levee's SSE protocol, written by hand. Once each member is the contract's
own, a stand-in that no longer matches the platform fails the build after the next `connect`, and no app writes Levee's
wire. Only a platform's: a vendor's request is its own paths, queries and SDK calls, not a record per action.
