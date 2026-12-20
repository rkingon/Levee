---
status: held
release: 0.12.1
from: a trial
---

# A user's consent to a vendor, in an app with no web

Superseded by [a user's consent begun and its callback checked by
Levee](a-users-consent-begun-and-its-callback-checked-by-levee.md): since 0.17.0 a Host part maps the consent's two
routes (`MapLeveeConsent`, one call since 0.18.0), so an app with no web needs none.

Held for 0.13: [a user's consent](../connections.md#a-users-consent) is shown as a web's two routes over `LeveeClient`. An app
with no web drives the authorize redirect and the code's return itself, and no page says where those routes live then.

**Why:** a consent is a browser's round trip, so an app that has none has a web to add (`dotnet levee generate web`) or a
client of its own to write; which of those the page shows is a choice of its own.
