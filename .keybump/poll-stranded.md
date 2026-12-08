---
bump: major
---

## Upgrading
- **The owner upgrades the schema, then the grants, before a polled source's Host starts on 0.11.0** (`LeveeSchema.Upgrade`,
  then `LeveeSchema.Grants`): a poll's fan-out takes the lease a running poll is held to and the cursors it listed, and a
  Host that polls doesn't start on an inbox without it. A node still on 0.10.0 fails its fan-outs once the schema is
  upgraded, and polls nothing until it's replaced; one on 0.11.0 polls every connection.

## Levee
- **A node that dies mid-poll no longer stops its source being polled for up to an hour (since 0.9.0):** a polled
  source's fan-out is unique within its `every`, not for as long as one runs, so one stranded `running` by its node's
  death no longer blocks every later one until Oxbow rescues it (an hour by default). A connection whose poll was
  stranded the same way is polled again once that poll's lease lapses, not once it's rescued; still never by two at once.
  Two fan-outs that overlap sweep only a cursor that hasn't changed since they listed, never one a later poll made.
