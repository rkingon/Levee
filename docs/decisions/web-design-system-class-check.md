---
status: held
release: 0.8.0
from: app-a
---

# Every class a web's markup names checked against the theme

Held: Levee.Web removes Tailwind's defaults, so a class no utility, role or step of the theme produces renders
nothing, and the page shows it; the build doesn't refuse it. Reopened once a check (a palette color, an arbitrary
value, a class built at run time, an htmx selector naming a class, a raw value in hand-written CSS) is proven on a
second app's markup.

**Why:** it reads Razor and C# class lists with a parser of its own and depends on Tailwind's internal design-system
API and stylelint; held back until it's proven on a second app's markup, so its false positives don't become every web's.
