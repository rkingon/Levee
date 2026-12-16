---
status: built
release: 0.17.0
from: a trial
---

# A scaffold's layout takes Plain, as the docs' pages pass it

Built: the `Shell` that `levee new --web` and `generate web` write declares `[Parameter] public bool Plain`, a page of links
alone (a sign-in that didn't finish, a session that couldn't be checked, a consent refused, a sign-out continued from
another site) rendering it plain, so a form the layout grows renders only where it isn't; and the scaffold's own sign-in
pages pass it as the docs' do. A test holds every attribute a docs page gives `<Shell>` to a parameter of the scaffold's.

**Why:** a trial pasted the docs' consent refusal page (`<Shell Plain="true">`) into a fresh scaffold: it built, and every
refusal was a 500, Blazor matching a component's parameters only as it renders. The docs' layout leaves its forms out of a
page of links alone, since the browser's antiforgery cookie isn't that page's to replace ([a page Levee's sign-in answers
with](../web.md#a-page-levees-sign-in-answers-with)); dropping `Plain` from the docs would drop that.
