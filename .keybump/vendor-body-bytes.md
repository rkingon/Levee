---
bump: minor
---

## Upgrading
- **An action's own `Accept` is the only one sent:** a request that sets `WithHeader("Accept", ...)` no longer also asks
  for `application/json` (or `text/event-stream` for a streamed send). An action that relied on both names both:
  `WithHeader("Accept", "application/vnd.acme+json, application/json")`.

## Levee.Http
- **A document read as its bytes:** an action's read takes a body that's no record (a PDF, an image, a tenant's export)
  with `reply.Bytes(expectedMediaType)`, held to that media type (another, or none, is `provider.unexpected_response`)
  and read within `MaxAnswerBytes`. Only an `Acts.Reads` action sent whole reads bytes; any other is answered
  `provider.unexpected_response` with its fix ([Vendor calls](docs/providers.md#a-document-read-as-its-bytes)).


## Levee.Testing
- **A provider's wire answers a document:** `VendorWire.AnswersBody(status, contentType, bytes)` answers the next send
  with a body that's no record, byte for byte under its media type, for an action that reads it with
  `reply.Bytes(expectedMediaType)`: what `StandInAnswer.Body` is to a stand-in
  ([Vendor calls](docs/providers.md#a-document-read-as-its-bytes)).
