---
bump: minor
---

## Levee
- **`IInboundFilter<TRecord>`, on a webhook's source beside `IInboundSource<TRecord>`:** `KeepsAsync(record, arrival, ct)`
  is asked once a delivery verifies and before anything of it is kept; false is answered 2xx and keeps no row, no dedupe
  marker and no job, counted `declined` on `levee.inbound.deliveries`. Its one lookup is `arrival.ReadAsync(read, ct)`, a
  read sent as the connection, and nothing the filter runs writes, enqueues, opens a stream, reaches a vendor (a billed read
  included) or reports usage. A timeout (`InboundOptions.FilterTimeout`, a second by default), a throw, a failed or
  unfinished read, an unreadable body, or more than 16 of a source's filters and reads at once keep the delivery, counted on
  `levee.inbound.unfiltered` by `levee.inbound.reason` ([guide](docs/inbound.md#declined-before-its-kept),
  [decision](docs/decisions/a-source-declines-a-verified-webhook-before-its-kept.md)).
- **`LeveeErrors.InboundFilterBusy` (`inbound.filter_busy`):** a filter's read past its source's bound.

## Levee.Inbound.Host
- **A webhook's envelope holds a copy of the request's headers:** what reads them after the request ended (a filter past its
  timeout) still reads them.

## Levee.Cli
- **`dotnet levee dev inbound` says when a source's filter declined the replay:** nothing was kept.
