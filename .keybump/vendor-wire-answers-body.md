---
bump: minor
---

## Levee.Testing
- **A provider's wire answers a document:** `VendorWire.AnswersBody(status, contentType, bytes)` answers the next send
  with a body that's no record, byte for byte under its media type, for an action that reads it with
  `reply.Bytes(expectedMediaType)`: what `StandInAnswer.Body` is to a stand-in
  ([Vendor calls](docs/providers.md#a-document-read-as-its-bytes)).
