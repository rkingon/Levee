---
bump: patch
---

## Levee
- **The check refusing another holder's credential (`Opened by another holder`) names how a holder's OAuth grant is begun
  and finished** (its holder's own call, or a person consenting for it, `Holders = Holders.Consent`), and the briefs of a held
  principal, a drain and a pipeline test carry what 0.22 adds to each.

## Docs
- **A vendor that rewrites the id it was sent:** an `Acts.Once` action's landing looks up a marker the app sets and the
  vendor answers with (the send id in a custom header or a metadata field), `Unknown` on a miss where its search lags
  ([An action the vendor holds to no key](docs/providers.md#an-action-the-vendor-holds-to-no-key)).
- **Granted actions under `dotnet levee dev`:** a provider sent under an OAuth grant goes to its sandbox, an emulator or
  the vendor (`--real`), and its product behaviour is a pipeline test's on its faked wire ([Providers](docs/dev.md#providers));
  [a stand-in for granted actions under dev](docs/decisions/a-stand-in-for-granted-actions-under-dev.md) is open.
- **[A list of hard rules atop each guide](docs/decisions/a-list-of-hard-rules-atop-each-guide.md)**, open: a load-bearing
  constraint goes into a rule's `Fix:` or a `[Brief]`'s `Shape` instead.
