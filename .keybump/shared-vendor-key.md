---
bump: major
---

## Upgrading
- **Every `Acts.ByKey` action's key changes once.** The vendor is sent a key made of the send id and the operation's scope,
  so a send made before the upgrade and sent again after it is a new act at the vendor. To upgrade without that, set
  `ProviderOptions.UnscopedKeys = true` where each keyed provider's options are set, deploy, then switch: pause what decides
  keyed sends, let every started send finish, reconcile or retire every intent already sent that could be sent again (a
  failed job, an operator's rerun), set it off on every node, resume (docs/providers.md, "Upgrading to scoped keys").
- **The owner upgrades the schema and grants** (`LeveeSchema.Upgrade`, then `LeveeSchema.Grants`): a Host with a keyed
  action, its keys scoped, doesn't start until `levee_vendor_key_secret()` is there and granted.
- **A keyed SDK call hands the SDK the key its call is handed:** `SendAsync(async (key, t) => await sdk.ChargeAsync(..., key, t), sendId, ct)`,
  in place of the send id.
- **An adapter's test reads the send id as `VendorSend.SendId`;** `VendorSend.Key` is what the vendor read. A test sending a
  keyed action with neither `AddLeveeVendorWire` nor `AddLeveePostgres` registers no secret, and its send is refused: register
  the wire.

## Levee.Http
- **An idempotency key for a vendor account several tenants share:** two tenants' equal send ids reach the vendor as two
  keys, an HMAC of the send id and the scope under the installation's secret, a 36-character UUID that says nothing of
  either; one send id in one scope is one key on every node, run and release. A key in a body's member is carried there by
  Levee, every other byte as written. `ProviderOptions.UnscopedKeys` keeps keys as before for an upgrade's deploy.
- **A send id that isn't well-formed text is refused** by `WithIdempotencyKey` and the SDK's keyed `SendAsync`
  (`ArgumentException`): an unpaired surrogate is written as U+FFFD, so two such send ids would be one key.

## Levee.EntityFrameworkCore
- **`levee_vendor_key_secret`:** made once with the schema, read by the runtime role through `levee_vendor_key_secret()`
  alone; a start check for a Host with a keyed action.

## Levee.Testing
- **`VendorSend.SendId`:** the key the action was handed; `AddLeveeVendorWire` registers a fixed secret for an adapter's test.
