---
status: built
release: 0.0.1-alpha.6
from: a trial
---

# Focus moving to another row's button when a row is pushed into a live list above it

`generate live` writes each row's id from its identity (`id="@($"notes-{item.Id}")"`), `generate action` its button's
from the row's and its own (`id="@($"notes-{item.Id}-archive")"`) and `generate form` its submit's, and their tests check
a push keeps them. [Live pages](../web.md#live-pages) says a pushed list's rows need them.

**Why:** the morph matches what a push brings to what the page holds by `id`, then by position. With no ids, a row
inserted above was matched to the focused row's place, and the reader's focus (and the next Enter) landed on the new
row's button, in Chromium and WebKit alike. Which member is a row's identity is the contract's, so the generators can
write it; a list written by hand writes it the same way.
