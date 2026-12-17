---
bump: major
---

## Levee.Analyzers
- **LEVEE280 refuses only a scheme the start would:** a scheme is offered by its display name, one definition the build and
  the start share, so an external scheme registered with a null or empty display name no longer fails the build, and one
  whose display name is read as the app runs is left to the start. Its Fix moves the registration as written, the scheme's
  name and display name kept (`auth => auth.AddOAuth("acme", <YourConfigureOptions>)`), where it dropped them.
- **LEVEE253 binds the removed consent calls' arguments as the compiler does:** by name in any order as well as by
  position, the extension's static call's endpoints too (`MapLeveeConsent(endpoints: app, callback: ..., finish: ...)`),
  where a named first argument went unnamed.
- **LEVEE211, a test's database that installs the app's modules says which drains it grants:** where Levee.Events is
  referenced, `new LeveePostgresOptions { Modules = ... }` without `Plan` or `DrainRole` fails the build, naming each:
  `Plan = LeveeOwnerPlan.Of(<YourRegisteredServices>)`, `DrainRole = "<yourDrainRole>"`, or `DrainRole = null` where no
  Host under test runs a drain.

## Levee
- **Every sign-in Fix compiles:** the third-party issuer's Fix sets `o.Issuer = new Uri("https://<your-host>/<your-mount>/")`,
  where it assigned a string to a `Uri`, and a consents read outside the provider names `o.ThirdPartyClients()`, where it
  wrote a literal `...`. A test compiles every `builder.AddLeveeHost(host => host.Identity(...))` a Fix or a Shape writes
  against sign-in's real options.

## Upgrading
- **A pipeline test's database that installs the modules says its drains (LEVEE211):** set
  `Plan = LeveeOwnerPlan.Of(<YourRegisteredServices>)` beside `Modules` where the Host under test declares a drain,
  `DrainRole = "<yourDrainRole>"` for one kept on a connection string, or `DrainRole = null` where none runs.
