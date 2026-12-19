---
status: built
release: 0.9.0
from: the maintainer
---

# A guest's work lost to another device, or to a cleared cookie

Superseded by [A guest moved only by its web's sign-in](a-guest-moved-only-by-its-webs-sign-in.md): since 0.15.0 a guest
has no link.

Built: a guest keeps a link back to itself, short of verifying. A web links to `/_levee/guest/link?returnUrl=`, and the
provider's page makes the link on request. A new link ends the last, and the link ends with the guest (promoted, merged or
swept). Its key rides after the `#`, so no server, proxy, log, span or referrer sees it: the provider's page script moves it
out of the address and posts it. The provider signs that browser in as the same guest, unless a person is signed in there,
and sends it back to the web registered for it (`/_levee/guest?resume=1`). That web asks for the guest it came back to
(`levee_guest=resume`) and never starts a new one. Using the link is using the guest, so it keeps it as long again. A
credential another browser's attempt attached to the guest (a password set before its code, a passkey) ends when the guest
becomes a person by another proof. Since 0.15.0 there is no link: a guest is held by its web's session alone and moved only
by that web's sign-in, and a link 0.14 made ends with the upgrade ([a guest moved only by its web's
sign-in](a-guest-moved-only-by-its-webs-sign-in.md)).

**Why:** a guest is held by one browser's cookie, and a second device or a cleared cookie lost what it made. Anyone holding
the link is that guest, just as anyone holding its cookie is: the link is the cookie made portable, kept out of every
address a server records.
