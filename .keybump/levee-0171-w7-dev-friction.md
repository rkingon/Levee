---
bump: patch
---

## Levee.Cli
- **`generate adapter` beside a hand-written adapter:** a port with one adapter and no setting is still refused, and the
  Fix now says both ways out: remove the adapter to replace it, or keep it serving by a setting that defaults to it
  (`[Port(SelectedBy = "Providers:<Name>", Default = "<its-name>")]`, `[Adapter("<its-name>")]`), after which the vendor is
  scaffolded and the setting left unset, so no Host moves to the vendor unasked
  ([its decision](docs/decisions/a-vendor-scaffolded-beside-a-hand-written-adapter.md)).

## Levee.Web
- **A page's refusal names its placeholder first:** the Fix for a page the web doesn't name (`ConsentRefused` and every
  other) and for a route constraint says what goes in place of `<YourConsentRefusedPage>` before showing
  `o.Pages.ConsentRefused<<YourConsentRefusedPage>>()`, so the doubled brackets read as a placeholder.

## Docs
- **NuGet's lag after a release** covers `dotnet tool update` and `dotnet tool exec levee.cli@<version>` (a `new` too), not
  only a restore's `NU1102` ([upgrading](docs/deploying.md#upgrading)).
- **A captured provider's key in Development:** what to set today, and why it's still asked for
  ([dev](docs/dev.md#inbox); [its decision](docs/decisions/a-captured-providers-key-in-development.md)).
