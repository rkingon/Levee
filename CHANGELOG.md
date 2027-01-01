# Changelog

## 0.35.0 (2027-01-01)

Sign-in codes a vendor makes and checks. An app hands its email or text codes to a verification service such as Twilio Verify, or to one of its own, through two operations: one has the code sent, the other asks whether what a person typed is right. The caps, the tries, lockout and single use stay Levee's.

**Upgrading:**

- **Sign-in's store has a migration** (`20261231000000_VendorCodes`): run the Tool before the Hosts, as on any release. An
  app that turns a channel to its vendor's codes does so once every Host runs this release; a code sent before the switch,
  either way, signs no one in, and its person asks for another.

### Levee.Identity
- **Sign-in codes a vendor makes and checks** (Twilio Verify, or a service of the app's own):
  `o.SignIn.SmsCodes(ask => new <YourSend>(...), tried => new <YourCheck>(...))`, and `EmailCodes` the same. The first
  operation answers the vendor's reference, the second a `SignInCodeVerdict`; the caps, tries, lockout and uniform
  answers stay Levee's ([A code its vendor makes and checks](https://github.com/rkingon/Levee/blob/main/docs/sign-in.md#a-code-its-vendor-makes-and-checks)).
- **`CodeState.SixDigits`:** whether a Code page's input may ask for six digits; a vendor's code has a form of its own.
- **A code-delivery operation that's `[Cached]` refuses the Host's start:** a kept answer would be a code never sent.
- A first-party check's `invalid_code` says "The code wasn't confirmed.", and Levee.Web's `sign_in.code_wrong` "That code
  wasn't confirmed: check it, or send a new one."

## 0.34.0 (2026-12-31)

One Levee platform connected to another. `dotnet levee connect` writes a typed client of the operations another platform grants this app, its failure codes and its subscriptions included, into the Adapter project, and its adapter answers in the app's own words.

**Upgrading:**

- **Bump the `levee` tool and the packages together:** an older tool can't read a catalog that has the new `[Secret]` and
  `[Personal]` marks.
- **Run `dotnet levee catalog --write` once, in the same change,** where a contract marks a member `[Secret]` or
  `[Personal]`: it publishes the marks, and an app connected to this platform then has them on its client's types. Until
  then `dotnet levee diff` and `check` fail, naming each mark the catalog doesn't record. None is breaking.

No migration.

### Levee
- **LEVEE130 takes a `Guid` send id's text** (`sendId.ToString()`, `$"{sendId}"`) where text is taken, so an operation that
  carries a `Guid` reaches an action keyed by a string without changing its contract.

### Levee.AspNetCore
- **`GET /ops/catalog`:** the operations `GET /ops` lists the caller, as `catalog.json` has them, every type they reach
  included. It moves with `o.Paths.Operations`.

### Levee.Cli
- **`dotnet levee connect <Platform> --url URL`:** another Levee platform's operations as a typed provider client in the
  Adapter project, written from the catalog it serves the app's OAuth client there: a method per operation, its records,
  its failure codes, its subscriptions as streams, and the client credentials that call it. Run again it says what the
  platform changed and takes it; `--check` fails CI on a change not taken; `--catalog FILE` connects to a platform whose
  Levee doesn't serve its catalog yet ([Another Levee platform](https://github.com/rkingon/Levee/blob/main/docs/providers.md#another-levee-platform)).
- **`catalog.json` says which members are `[Secret]` or `[Personal]`** (`"secret": true`), which a connected client's types
  are then marked as. `dotnet levee diff` names a mark added or gone, never as breaking.

### Levee.Http
- **`[Provider("billing", Platform = true)]`:** a provider that is another Levee platform, on the contract's own wire.
  `ProviderRequest.Watch(operation, input)` opens a subscription, `reply.Answer<T>()` reads a result with the failure the
  platform said, and `reply.Items<T>()` reads a subscription's items. `connect` writes all three.
- **`answer.MapRefusals(e => ...)`:** the other platform's failures in the app's own codes, in its adapter; one it doesn't map
  is `provider.unexpected_response`.
- **A platform's stand-in answers only the operations it writes,** and `Vendor.Refuses(Error.NotFound(code, message))` answers
  as the platform refusing would.
