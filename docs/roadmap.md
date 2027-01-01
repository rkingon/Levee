# Roadmap

What's planned for the next releases; each item becomes a decision in `docs/decisions/` once it ships. A release's
section leaves once it ships: what shipped is in [the changelog](../CHANGELOG.md), its earlier releases in
[docs/changelog](https://github.com/rkingon/Levee/tree/main/docs/changelog), and the decisions.

## 0.26.0

- **A read that records a write of its own, and a read that waits for the write in flight:** proposed as the headline,
  open until it's taken. A read names the idempotent, versioned writes it may record (`Records`), each committed apart
  through the pipeline, and a write and a read name one lock (`[OneAtATime]`), the read waiting for the write in flight
  before its snapshot: [a read that records a write of its own](decisions/a-read-that-records-a-write-of-its-own.md),
  [a read that waits on a lock](decisions/a-read-that-waits-on-a-lock-sees-what-committed.md).

## Later

- **A staff connection's length chosen on the consent page:** the app offers several lengths and a default
  (`s.Refreshes(offers, byDefault)`), and the staff member picks one as they connect a client:
  [a staff connection's length chosen as it's granted](decisions/a-staff-connections-length-chosen-as-its-granted.md).
- **A connected platform's own fault partway through a subscription, as transient as on a call:** a 5xx answered to a call is
  `provider.unavailable`, where the same fault after a stream's first item is the platform's `internal`, which `MapRefusals`
  makes `provider.unexpected_response`, never worth another try. Aligned, or the reason they differ recorded:
  [another Levee platform](decisions/another-levee-platform-connected-by-its-catalog.md).
