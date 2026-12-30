---
status: built
release: 0.32.0
from: a trial
---

# A field searched as words and as an identifier

A field may be words and one identifier at once: `s.Words(x => x.Phone).Phone(x => x.Phone)` finds `+1 305-555-0134` whole
by the phone, first, and `jose 0134` by the words. A field named twice as words, or as two identifiers, is still refused
(`FieldTwice`). And an address typed among other words (`jose j.oconnor@example.com`) is that word matched exactly where it's
the row's email whole, so the email needn't be searched as words for it.

**Why:** a person types a phone or an email both ways: whole, from a card or a message, and as a fragment beside a name. Each
role is stored and matched by its own normalisation, so one column read twice is two fields, never one counted twice; two
identifiers of one column would match the same text two ways and rank it against itself.
