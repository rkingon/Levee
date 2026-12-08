---
status: built
release: 0.11.0
from: app-a
---

# A vendor's answer read as it arrives

Built: an action sends with `StreamAsync` and answers a `ProviderStream<T>` of the vendor's server-sent events, each read
into its record as it comes ([A streamed answer](../providers.md#a-streamed-answer)). It's sent again only before its
first byte, then held to `StreamIdleTimeout` and `MaxStreamBytes` in place of the call's total timeout and
`MaxAnswerBytes`; a failure mid-stream is Levee's code, thrown from the enumeration, and its logs are the exchange's shape.
`VendorWire.Streams` fakes one in a test.

**Why:** a model's answer streams, and the provider client read a whole answer within 30 seconds and 4 MiB, so an app
that streamed one called the vendor around `Levee.Http`, with none of what it holds.
