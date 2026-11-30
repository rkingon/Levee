---
status: open
release: 0.0.1-alpha.6
from: the maintainer
---

# A tooltip shown on hover and focus, with no script

Open: a tooltip in a web is a toggletip, a `popover` its button opens (`popovertarget`), placed by CSS anchor
positioning; a plain hint is `title`. Levee's markup doesn't show one on hover.

**Why:** showing a popover as the pointer rests on its control, or focus reaches it, with no script is `interestfor` and
`popover="hint"`, which not every browser a web serves has yet, and `popover="hint"` where it isn't known is a manual
popover that nothing closes. A toggletip works by touch, keyboard and pointer alike today; once interest invokers are
everywhere, the same markup gains them without a change of shape.
