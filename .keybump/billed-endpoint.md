---
bump: major
---

## Upgrading
- **Run `UpgradeLeveeSchema` and the grants again, before deploying:** a Host with a billed action doesn't start until
  the installation's billed-send writers name a tenant endpoint's origin, and a read of `IBilledSends` (a reconciling
  Host's, with no billed action of its own) fails until then. An instance of 0.9.0 still running through the upgrade
  keeps recording by its own writer, which names none.

## Levee
- **`BilledSend.Origin`:** the origin of the tenant's endpoint a billed send went to (its scheme, host and port), never
  its path or query; null for a send to a provider's own address and for every send recorded before
  ([decision](docs/decisions/a-billed-send-names-its-endpoints-origin.md)).

## Levee.Http
- **A tenant's endpoint takes a billed action:** `AddLeveeEndpointProvider` no longer refuses
  `[ProviderAction(..., Billed = true)]` at start; each send is recorded as a vendor's is, naming its endpoint's origin
  ([guide](docs/providers.md#which-connection-it-was-made-with)).

## Levee.EntityFrameworkCore
- **`levee_billed_send.origin`**, written by `levee_billed_send_begin`'s new form (and its job's); 0.9.0's forms forward
  to it, naming none.

## Levee.Testing
- **`BilledSendRecorder` records the origin** as the database does.
