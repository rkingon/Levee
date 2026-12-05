---
status: built
release: 0.0.1-alpha.6.12
from: a consumer
---

# HTTP Basic from two members of a sealed credential

Built: `ProviderCredential.Basic(sealed, c => c.Username, c => c.Password)`, and `ProviderCredential.Basic(connection,
username, password)` for one the app holds: `Authorization: Basic`, the two joined by a colon as UTF-8, in base64 (RFC
7617), encoded as it's sent and never kept encoded; the password may be empty, as a vendor that takes its key as the
username has it. A username with a colon, or either with a control character, is
refused where it's made, or, sealed, answered `provider.credential_unreadable` at the send.

**Why:** a vendor that takes Basic had the app encode it, so the pair was kept pre-encoded in a single member, or opened by
hand; either way the record held a value that isn't the vendor's credential, and its username and password couldn't be
rotated apart. Basic is one more place a per-call credential goes, as `Bearer` is.
