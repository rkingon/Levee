---
bump: minor
---

## Levee.Identity
- **The device authorization grant:** `connect/device`, and `/Identity/Account/Device`, where a person signed in however the
  app signs people in allows or denies a device, on the sign-in pages' layout (`_LeveeIdentityLayout`); a device is
  registered with `LeveeIdentitySetup.DeviceClientAsync`, its token the person's, kept going by refresh tokens
  ([Sign-in](docs/sign-in.md#a-device), [built](docs/decisions/device-authorization-grant.md)).
