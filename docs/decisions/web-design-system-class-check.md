---
status: open
release: 0.0.1-alpha.6
from: app-a
---

# Every class a web's markup names checked against the theme

Open: an app's Vite plugin refused a class no utility, role or step of its theme produces (a palette color, an arbitrary
value, a class built at run time), an htmx selector naming a class, and a raw value in hand-written CSS. Levee.Web
removes Tailwind's defaults, so such a class produces nothing, but the build doesn't yet fail on it.

**Why:** it reads Razor and C# class lists with a parser of its own and depends on Tailwind's internal design-system
API and stylelint; held back until it's proven on a second app's markup, so its false positives don't become every web's.
