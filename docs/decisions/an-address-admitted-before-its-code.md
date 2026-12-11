---
status: held
release: 0.12.2
from: a consumer
---

# Which addresses a code is sent to, admitted before it's sent

Held: the code's delivery is the app's own operation (`o.SignIn.SmsCodes(...)`), sent with the address, and it decides
what to send: one to an address the app doesn't serve (a country it doesn't text) sends nothing, and the page answers the
same as for any address. Who signs in once a code is redeemed is the app's decision (`o.SignIn.Decides(...)`).

**Why:** both places the app decides already see the address or the person; a third hook would be a second place to say
the same rule.
