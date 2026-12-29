---
status: built
release: 0.29.0
from: the maintainer
---

# A consent page grouped, selected and counted without script

Built: Levee's default consent page groups words by what's before their first dot, each by its line first and the word
beside it, a write marked as changing data, a word new since the last grant marked new, in a plain light style of its own.
Staff select every word or none, for the page and for each group, and see how many they've selected and how many change data
beside Allow, all without script: the buttons post to the consent page itself (wherever the Host moved it, under its path
base), never to the authorization endpoint, so nothing is answered until Allow; the count follows each box by CSS, and the
server writes it where styles are blocked. A member's consent is laid out alike, with no boxes. The page appends its framing
policy to the Host's own rather than replacing it, and stays the app's to replace (`o.Pages.Consent<T>()`), whose words carry
`Group`, `Mutates`, `Selected` and `New`.

**Why:** a staff connection over Levee's administration asks a dozen words; a flat list of raw words, re-ticked one by one,
is what people skim and click through. A Host's policy may block inline script, so nothing depends on it.
