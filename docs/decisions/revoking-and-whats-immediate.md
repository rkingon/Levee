---
status: built
release: 0.8.0
from: a consumer
---

# Removed someone: are they still in?

Documented: a member removed from a partition is refused there at once, since every one of its operations reads the
membership as it opens; an API key revoked or expired stops at once, since every request reads its row. A refresh token
revoked (a web's session, a device's) is refused at its next use. An access token revoked is inactive at introspection at
once, and accepted by the Host until it expires, `AccessTokenLifetime` (15 minutes by default); a registered client removed
gets no new token. The Host validates tokens locally, with no store read per request. A client a scope registers is
[read on every call](oauth-clients-registered-in-a-scopes-write.md), as a key is: revoked, it stops at once.

**Why:** checking every request's token against the store would cost a read per request to cut off the minutes an access
token has left, where what a person may reach is already read per partition from membership. The lever for a faster
cut-off is a shorter lifetime.
