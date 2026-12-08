---
bump: minor
---

## Levee.Http
- **`StreamAsync<T>(request, ct)`: a vendor's answer read as it arrives**, its server-sent events each read into the
  vendor's record, answered as a `ProviderStream<T>` to enumerate once. `StreamAsync(request, read, ct)` with
  `reply.Events(e => ...)` reads events by name, each answering an `EventRead<T>`: an item (`e.Read<T>()`, with `Map` and
  `Bind`, or `EventRead<T>.Item(value)`), `e.Skip()`, `e.End()`, or a failure, any `Error` (`e.BrokeOff(why)`,
  `e.Unexpected()`); `e.DataIs("[DONE]")` compares a sentinel, and `endsWithEvent: true` is for a vendor that always ends
  with a last word.
- **A streamed answer is sent again only before its first byte**, by Levee's retries, a handler of the provider's or a
  credential had again alike, then held to `ProviderOptions.StreamIdleTimeout` (30 s)
  and `MaxStreamBytes` (16 MiB) in place of the call's total timeout and `MaxAnswerBytes`, which still bound its refusals.
  It asks for `text/event-stream`. A failure mid-stream is thrown as `OperationFailedException` with Levee's code
  (`provider.unavailable` for a break, a silence or a cut-off; `provider.unexpected_response` past the cap or for an event
  its read refuses). Its call's span and log carry its events and bytes, never its data.
- **A read that opens a stream's events and answers something else is refused** at run time: nothing would read them.

## Levee
- **An `OperationFailedException` a handler lets go is its result**, held to its contract and rolled back as a returned
  failure is, and a subscription's handler that throws one ends with its error, held to its contract, rather than `internal`.

## Levee.Testing
- **`VendorWire.Streams(status, events => ...)`**: a streamed answer faked, `Event(record, name)` or `EventData(json, name)`
  in order, then its end, `BreaksOff()` or `GoesIdle()`; its status credited as any answer's (LEVEE127).

## Levee.Analyzers
- **LEVEE023 holds a streamed answer's events to the vendor's records** (`StreamAsync<T>`, `reply.Events<T>()`,
  `ProviderEvent.Read<T>`), and an event's read, with a message of its own, to answering a vendor's break with
  `e.BrokeOff(...)`, not `Error.Unavailable`.

## Docs
- [Vendor calls](docs/providers.md#a-streamed-answer) has a streamed answer: its send, its bounds, its failures and its test.
