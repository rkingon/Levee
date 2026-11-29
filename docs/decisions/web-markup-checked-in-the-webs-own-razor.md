---
status: held
release: 0.0.1-alpha.6
from: the maintainer
---

# A web's element tags checked across every project that renders its markup

Held: LEVEE027 reads the `.razor` files of the project being built and its own `ui/src/elements`. Markup in the app's
shared Web project, or written in C# (a `RenderTreeBuilder`, a string), isn't read, so an element only a shared component
shows is reported unused, and a misspelled tag there isn't caught by the build (the loader still says so in the
console).

**Why:** an analyzer sees one compilation's files; reading a referenced project's markup means shipping its sources as
the reference's, which no build does. The shape that holds: elements live with the markup that shows them, in the web
whose `ui/` builds them; a shared Web project shares C# plumbing and components without tags of a web's own.
