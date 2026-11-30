---
status: built
release: 0.0.1-alpha.6
from: a trial
---

# A fragment whose markup reads what its `OnInitializedAsync` awaited

Built: a component that shows what the platform answers derives `Fragment<TData>`. Its `LoadAsync` sends through the
`LeveeClient` as the page's caller, and the markup renders once, after it, reading `Data`, typed and never null. A failed
load ends the render as `.OrFail()` does. In a post fragment a validation failure, the platform's or the web's own
(`return Refuse("text", "...")`), is the form's `Refused`, answered 422. A live page's stream renders what it pushes
through the same load. `Fragment<TData>` seals the async lifecycle, and LEVEE036 refuses an override of
`OnInitializedAsync` or `OnParametersSetAsync` on any component in a web. A fragment that sends nothing stays a plain
component, its work in `OnInitialized`. The sample, the docs' web and the scaffold load first, and the scaffold's page
tests stub a platform that answers late.

**Why:** static rendering doesn't wait for `OnInitializedAsync` before it renders. A component that awaits there renders
once as the await begins, and that render reads what hasn't loaded. The scaffold's `/ping` fragment (`Pong!.At`)
answered 500 against a real Host. Its test passed, because the stub answered at once and the await ended before
anything rendered. Every fragment that reads data has this trap. A null check in each one is a fix each author has to
remember, and the test that would catch a missing one passes anyway.

Detecting "awaits, then reads the result in markup" isn't reliable: `?? []`, a guarded `@if` and a helper method all
hide the read. What is reliable is the await itself. No override of the async lifecycle can render safely unless the
markup guards every read, and `LoadAsync` already covers what one would do. So the rule refuses the override, not the
read. A load runs once per component: a parent that renders twice sets the parameters again, and that call waits for the
same load instead of sending a second time or rendering before it.
