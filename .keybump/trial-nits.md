---
bump: minor
---

## Levee.Identity.Host
- **The second factor's code that locks the account sends the person to the Lockout page**, as the password that locks it
  does: the password already proved whose account it is. A sign-in code to an address still answers every wrong try alike.
- **The sign-in page and an external login read their scheme and its holder by key:** EF no longer warns of a
  `FirstOrDefault` without `OrderBy` as a Host with an external login serves its Login page.

## Levee
- **A flag the app neither sources nor plans** names `services.AddSingleton<IFlagSource, <YourFlagSource>>()` in its `Fix:`,
  as plans.md registers one.

## Levee.Http
- **An answer past what its provider reads** names the setting that capped it, `ProviderOptions.MaxAnswerBytes` (or
  `MaxStreamBytes` for a stream), and its `Fix:`: raise it where the contract answers that much, else ask for less.

## Levee.EntityFrameworkCore
- **The start check of a write held to a root it may only read** names the policy in a fixed order, so EF no longer warns
  of a `FirstOrDefault` without `OrderBy`.

## Levee.Cli
- **`levee new --sign-in`'s decision stub logs why no one signs in**, a Warning with its `Fix:`, and still refuses; the
  delivery stub's `Fix:` says to drop `sign_in.delivery_unwired` from the operation's `Errors` and its test once it sends.

## Levee.Analyzers
- **LEVEE039 leaves a feature filter's own parameters to it:** Microsoft.FeatureManagement's `context.Parameters` in the
  method implementing the filter's `EvaluateAsync`, and what its `BindParameters` is handed, are the feature's definition,
  not a setting; the same filter's read of the app's configuration is still refused.
- **LEVEE127's `Fix:` for a vendor status names `AnswersBody`** for an action that reads a document as its bytes.

## Docs
- sign-in.md: the enrollment page's routes, under `LeveeIdentitySession.Scheme`, finding the account by its `sub`, its key
  labelled with the person's email; a later password's challenge ends an earlier one for the same authenticator or address.
- web.md: the app's own sign-in page's GET, and which endings redirect (`SignOutAsync` doesn't).
- admin.md: what app code sending `levee.credentials.*` is answered.
