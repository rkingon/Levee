---
bump: major
---

## Upgrading
- **Sign-in is a module of Levee's own, `Levee.Identity`, and its Host side is a package of its own, `Levee.Identity.Host`.**
  Three references change, and the app doesn't compile, or its Host doesn't start, until each has ([deploying](docs/deploying.md#from-016-to-017)):
  - the Adapter project that declares the app's context references the module, `<PackageReference Include="Levee.Identity" />`
    (where a Host kept referencing it alone, LEVEE210 names the project);
  - the Host that signs people in references `Levee.Identity.Host` in its place (`AddLeveeIdentity`, `MapLeveeIdentity` and
    the namespace `Levee.Identity` are unchanged; LEVEE196 holds both called, LEVEE198 the module composed);
  - the Tool references `Levee.Identity.Host` too, for `LeveeIdentitySetup` (unchanged).
  ([Sign-in as a module of Levee's own](docs/decisions/levee-identity-as-a-module.md))
- **The owner installs it, every deploy:** after a migration calling `migrationBuilder.UpgradeLeveeSchema()` of this release,
  the Tool's `LeveeSchema.Modules(LeveeComposition.Modules)` before the grants, then `LeveeIdentitySetup.MigrateAsync` and
  `LeveeIdentitySetup.Grants` as before ([from 0.16 to 0.17](docs/deploying.md#from-016-to-017)). A Host composing the module doesn't start until it's installed and its functions
  granted. Every user, passkey, external login, consent, OpenIddict application, authorization and token, and web session
  is kept: the store, its schema, its role and its migrations are the same. The platform's staff grants are kept too: the
  module's install takes over `levee_staff` and `levee_staff_link` as core's upgrade made them.
- **`o.Staff()` is the module's:** it compiles where the app composes `Levee.Identity`, from the project that declares its
  context; `IStaff` stays in `Levee`, refused at its call where the module isn't composed ([deploying](docs/deploying.md#from-016-to-017)).
- **Sign-in's options are the Host's:** a helper of a Composition or a Host part taking `SignInMethods` or
  `LeveeIdentityOptions` moves to the Host, since only a Host (or its Tool) references `Levee.Identity.Host` (LEVEE002).
  `AddLeveeSchemeSecrets` stays the Composition's, now in `Levee.Identity` ([deploying](docs/deploying.md#from-016-to-017)).
- **`LeveeOwner.AdoptClientAsync` refuses where the identity provider's store is from before 0.17.0:** run
  `LeveeIdentitySetup.MigrateAsync` first, as the Tool does every deploy ([deploying](docs/deploying.md#from-016-to-017)).

## Levee.Identity
- **New, the module `identity`:** the platform's staff (`o.Staff()`, `IStaff`'s store and its tables) and where a supplied
  scheme's secret is sealed (`AddLeveeSchemeSecrets`, now `LeveeSchemeSecrets`), composed by one reference from the project
  that declares the app's context.
- **Everything else moved to `Levee.Identity.Host`**, namespace kept.

## Levee.Identity.Host
- **New: sign-in's Host side** (`[assembly: LeveeModuleHost("identity")]`): `AddLeveeIdentity`, `MapLeveeIdentity`, the pages,
  OpenIddict's server and validation, the stores and `LeveeIdentitySetup`, moved from `Levee.Identity`.
- **A Host activating it without composing the module doesn't start**, with the reference to add.
- **The identity store answers the owner's adoption** (`identity.levee_client_held`, made by `LeveeIdentitySetup.MigrateAsync`),
  so Levee's core reads none of its tables.
- **A bearer token is routed to a scheme the Host activates beside it as that scheme declares** (`AddLeveeApiKeys`), never by
  its name.

## Levee
- **`LeveeOptions.Staff()` moved to `Levee.Identity`.**
- **`IStaff`, `IConsents` and `IAddressHolders` refuse their call with the fix** in a process that doesn't compose the module or
  serve its Host side, where they had no registration.

## Levee.EntityFrameworkCore
- **Staff are no longer core's:** `LeveeSchema.Upgrade` makes no staff tables, `LeveeSchema.Grants` grants their functions as
  the module's, and the Host's start asks of them what it asks of every composed module.
- **`LeveeOwner.AdoptClientAsync` asks the identity provider's store** whether the id, or its tokens' subject, is already its own.

## Levee.Cli
- **`dotnet levee dev`, `generate web` and `diagram` find sign-in by the Host's reference to `Levee.Identity.Host`**: a worker
  composing the module alone signs no one in.
