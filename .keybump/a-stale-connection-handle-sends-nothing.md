---
bump: major
---

## Upgrading
- **The owner upgrades the schema, then re-runs `HoldAggregates`, before a Host keeping OAuth grants starts on 0.12.0:**
  `LeveeSchema.Upgrade` (`migrationBuilder.UpgradeLeveeSchema()`), then a new migration calling
  `migrationBuilder.HoldAggregates<AppDbContext>()`, which puts the trigger that retires a grant on every table mapping an
  `OAuthGrant`. Until both have run, such a Host doesn't start. A row removed, or regranted, before the trigger was
  installed retires nothing; only an operation in flight across the migration could still hold its handle.

## Levee.EntityFrameworkCore
- **A connection's handle loaded before its row was removed or its grant replaced consents to nothing and sends
  nothing** once that change commits, whatever made it: an operation, a platform operation that disconnects nothing, a
  set-based write, or another trigger. The table's trigger retires the grant in the change's own transaction; a stale
  consent answers `provider.consent_superseded` with its code spent, a stale send `provider.consent_required` (or
  `provider.consent_superseded` for a call already holding the consent), and a delayed disconnect never makes it
  consentable again.

## Docs
- **[Connections](docs/connections.md#a-users-consent):** the window a stale handle had is gone; what retires a grant,
  and what each stale call answers.
