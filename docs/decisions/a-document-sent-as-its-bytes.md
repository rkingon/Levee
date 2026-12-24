---
status: built
release: 0.22.0
from: a consumer
---

# A document sent as its bytes, or as parts beside its metadata

Built: an action sends a body that's no record as its bytes, `ProviderRequest.Post(path, ProviderContent.Bytes(mediaType,
bytes))` (and `Put`, `Patch`, to a path or a tenant's endpoint), or as parts: `ProviderContent.Related(...)`, a
`multipart/related` body (its root's type named, as RFC 2387 asks), as Google's uploads take a file's metadata and its bytes,
and `ProviderContent.FormData(...)`, each part named. A part is one of the vendor's records, `ProviderPart.Json(record)`, held
to LEVEE023's rule for a body, or a document's bytes, `ProviderPart.Bytes(mediaType, bytes)`. It's written once per call,
its boundary made of what its parts carry, so every attempt and the send after a 401 carry the same bytes under the same key
and a recording finds them; every credential takes it, a grant's included, and every hold of a send holds it (its origin, no
redirect, its key, a billed send's record, a once marker, its events and traces), its bytes never logged or shown. A
stand-in reads what was sent (`StandInRequest.Bytes`, `ContentType`, `Parts`), as a test does on its faked wire
(`VendorSend.Parts`), each part a `SentPart`.

Levee keeps a copy of the bytes it's handed and, for parts, the body as framed, and streams nothing. `ProviderOptions.MaxRequestBytes`
(32 MiB unless raised, 1 KiB to 256 MiB) bounds the body as written, measured part by part before anything is framed; past
it the send is `provider.request_too_large`, nothing recorded or sent, its message the fix. A key in a member of a document
is refused with where it goes instead (a header or the query).

**Why:** a vendor's upload (an attachment saved to Drive, a scan filed with an invoice) takes a document, and Levee's sends
took only records: the one way to send bytes was a vendor's SDK through `Transport()`, which can't carry a grant, so a
consent's upload had no shape at all. A document is the app's bytes, held to nothing of the vendor's, so the record rule
stays for every record in it (its metadata) and for JSON and forms, which are records and refused as bytes.

Not taken: a stream. A send is written once so every attempt is the same bytes, which a stream read once can't be; a
document past what a call should hold is the vendor's resumable upload, sent in pieces, an action per piece, each a
document within the bound.
