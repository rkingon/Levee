---
bump: minor
---

## Levee
- **`ProductEvent.Holder`:** a held call's events carry its holder, committed from the audit's `holder`, observed from
  what the call held; null holding none and on every record from before 0.17.0
  ([product events](docs/events.md#two-sources)).

## Levee.Events
- **A drain reads the audit's `holder`,** and a schema not yet upgraded drains as before, every holder null.
