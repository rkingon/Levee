---
bump: minor
---

## Upgrading
- **A Host composing a drain checks its role as it starts:** a drain whose role lacks what `LeveeSchema.DrainGrants` gives
  it, whose login (`Postgres:Logins:drain`) is unset, or that can't connect, refuses the start, naming the Tool's step. A
  Tool that already makes the role and grants it after Levee's grants changes nothing; a 0.16 drain's role holds the same
  grants ([deploying](docs/deploying.md#from-016-to-017)).
- **A pipeline test's database makes the drains' role with the events module:** `LeveePostgresOptions.DrainRole` unset is
  `drain` wherever `Modules` hold Levee.Events, its login in `LeveePostgres.Settings`. A fixture that set
  `DrainRole = "drain"` may drop it; one whose Host drains only where the login is set (the docs' composition) now drains in
  its tests ([deploying](docs/deploying.md#from-016-to-017)).
- **`Oxbow.DataProtection` comes with `Levee.Inbound`:** an app's own `PackageVersion` and `PackageReference` for it may go ([deploying](docs/deploying.md#from-016-to-017)).

## Levee.Events
- **A drain's role checked as the Host starts:** asked as itself for the drains' grants (the schema, the audit's reads and
  its own policy on each, none restrictive narrowing it, the events module's tables, privilege by privilege, and its replay's functions); refused with
  the Tool's step (`LeveeSchema.Roles(..., drain)`, `LeveeSchema.DrainGrants(drain)` after Levee's grants) and the
  fixture's option ([decision](docs/decisions/a-drains-role-composed-by-the-fixture-and-checked-at-start.md)).

## Levee.Testing
- **The drains' role composed with the modules:** `LeveePostgres.StartAsync` makes and grants it where `Modules` hold one a
  drain reads, `drain` unless `DrainRole` names another, refused where it's the fixture's app or jobs role.
- **A signed send read in a test:** `VendorSend.Header` reads a signed send's `webhook-id`, `webhook-timestamp` and
  `webhook-signature`, and `VendorSend.Bytes` is the body exactly as sent, so a test verifies a Standard Webhooks
  signature as the tenant's receiver does ([decision](docs/decisions/a-signed-sends-headers-read-in-a-test.md)).

## Levee.Inbound
- **Brings `Oxbow.DataProtection`** at the version of Oxbow it takes; the sealing check names `AddArgsEncryption(...)` alone
  ([decision](docs/decisions/inbound-brings-its-args-protectors-package.md)).

## Docs
- **What composing drains asks** ([Product events](docs/events.md#product-analytics)), the docs' Tool making and granting
  the drains' role ([the Tool, whole](docs/postgres.md#the-tool-whole)), and the fixture's `Modules` and `DrainRole`
  ([Testing](docs/testing.md#what-the-database-holds)).
- **A signature verified by hand in a test** ([Webhooks](docs/webhooks.md#testing-it)).
- **What a vendor's source takes, and why each is the app's** ([A vendor's deliveries](docs/inbound.md#you-write)).
