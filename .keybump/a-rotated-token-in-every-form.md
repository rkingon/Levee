---
bump: patch
---

## Levee.Web
- **A token rotated mid-page reaches a plain form too:** after `RotateAntiforgery` (a sign-in, or a guest given back,
  mid-page), the runtime put the new token only in htmx's header, so a plain form already on the page posted its old field
  and was refused `antiforgery.invalid`; it now fills the antiforgery field of every form whose every submission is a POST
  to this web, beneath its path base (fields and buttons owned by `form=` included), never a form that can post elsewhere
  or by GET.
