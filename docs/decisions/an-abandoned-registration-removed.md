---
status: built
release: 0.9.0
from: the maintainer
---

# A password's registration that never confirmed its address, left in the store

Built: a registration with a password, where a code confirms its address, is recorded with its account in one transaction
(`identity.levee_registrations`). Confirming the address ends it, and the provider's sweep removes an account whose code never
came, an hour on, in the statement that checks it's still unconfirmed. Its code then signs no one in. An account with no
confirmed address by design (a passkey's, an external login's, a password's where no code is declared) has no such record,
and is kept, as is one made before this release.

**Why:** such an account matches nothing (its address isn't confirmed, its username is its id) and could only pile up. Telling
it from an account unconfirmed by design takes knowing how it was made, which only the registration knows as it happens.
