---
bump: minor
---

## Levee.Testing
- **`LeveeEd25519Webhook.Delivery(path, privateKey, body, signatureHeader, text, timestampHeader, separator)` and
  `LeveeEd25519Webhook.PublicKey(privateKey)`:** an Ed25519 delivery a test signs at the Host's time, as Telnyx or Discord
  signs it, to post through the Host's route
  ([its decision](docs/decisions/an-ed25519-source-tested-through-the-hosts-route.md)).
