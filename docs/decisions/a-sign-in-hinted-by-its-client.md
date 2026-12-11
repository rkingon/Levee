---
status: built
release: 0.13.0
from: a consumer
---

# A sign-in hinted by the client that asks for it (`login_hint`)

Built: the sign-in page reads `login_hint` from the authorization request it's taking the person back to (the return
address a first-party or a third-party client's authorization carries to it), and prefills the code field of its kind
with it, in the form sign-in keeps it. One hint, read once as an email where it has an `@`, otherwise a phone number of
`+`, digits and the punctuation people write one with, and only for a code method the Host declares. It sends no code,
looks up no account and signs no one in; a hint of no address, of an undeclared method, or given twice is ignored. A
phone number's `+` comes encoded (`%2B`), since a query's `+` is a space.

**Why:** a client that already knows who's arriving (a link sent to a lead, an app's own account screen) had the person
type an address it holds, and OpenID Connect names the parameter for it. Classified before it's checked, since the
permissive phone field would read `+call12345678` as a number and an email beginning with `+` as one too.
