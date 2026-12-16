---
status: built
release: 0.17.0
from: the maintainer
---

# Sign-in as a module of Levee's own, with its Host side

Built ([Sign-in](../sign-in.md#you-write)): sign-in is the module `Levee.Identity` (`identity`), composed by one reference
from the Adapter project that declares the app's context, and its Host side is `Levee.Identity.Host`, which the Host
references beside it, activates with `AddLeveeIdentity` and maps with `MapLeveeIdentity`, as the 0.14 Host part's contract
has it. A worker sharing the Composition composes the module and serves none of sign-in: no identity login, no certificates,
no sign-in options.

- **What every process composing the app gets is the module's:** the platform's staff (`o.Staff()`, `IStaff`'s store, its
  tables and functions, installed by `LeveeSchema.Modules(LeveeComposition.Modules)`; the install is the SQL core's upgrade ran
  until 0.17.0, so it takes over `levee_staff` and `levee_staff_link`, rows and all), and where a supplied scheme's secret is
  sealed (`AddLeveeSchemeSecrets`, which a Composition calls since it names the Domain root).
- **What only a Host serves is the Host side's:** Identity's users and OpenIddict's server and validation, the pages, the
  sweep, third-party clients and their consents (`IConsents` reads the identity provider's authorizations), a scheme's secret
  opened at its code's redemption, dev's sign-in and its codes' capture. `IStaff`, `IConsents` and `IAddressHolders` stay in
  `Levee`; in a process that doesn't serve them, their calls are refused with where they're served.
- **The identity store and its role stay sign-in's own:** one store per database, in the `identity` schema, on the identity
  login, migrated and granted by the owner verbs `LeveeIdentitySetup.MigrateAsync` and `Grants`, which the Tool reaches through
  the Host side. Nothing in it moves, so every account, passkey, external login, consent, token and web session is kept.
- **Levee's core reads none of the store's tables:** the owner's adoption of a registered client asks the store
  (`identity.levee_client_held`, made by its own migrations) whether the id, or the subject its tokens would carry, is already
  the provider's, from whichever schema adopts; a store from before it can answer is refused until it's migrated.
- **The default scheme routes a bearer token by what each scheme beside it declares** (`AddLeveeApiKeys` declares the keys it
  takes), and a registered client reaches the token endpoint through core's store of them (`IRegisteredClientStore`): the
  OpenIddict side names no other module.
- **A Host activating the Host side without the module** fails the build where the generator composes (LEVEE198) and its start
  otherwise, with the reference to add. `dotnet levee dev`, `generate web` and `diagram` find sign-in by the Host's reference to
  `Levee.Identity.Host`.

Not taken:
- **The whole of sign-in in the module:** every process composing the app, a worker among them, would carry ASP.NET Core's
  Identity, OpenIddict's server and the pages, and the Host side's contract would be broken for the module that needed it most.
- **Sign-in's options in the module, for a Composition's helper:** `SignInMethods` and `LeveeIdentityOptions` configure the
  Host side's activation and carry its types (ASP.NET Core Identity's options, a supplied scheme's); a helper that sets them is
  the Host's.
- **The identity store in the module's install:** it's a schema and a role of their own with two contexts' EF migrations,
  which `LeveeSchema.Modules`' one statement in Levee's schema neither names nor runs; its owner verbs stay its static API.
- **The adoption's question in the module's schema:** a schema that adopts needn't compose the module, while the store is
  every schema's in the database.
- **A rule for an upgrade's missing reference:** the compiler already refuses a call the references don't bring; the change
  note says which package brings it.

**Why:** sign-in came with every Host referencing Levee.Identity, and its staff with Levee's core whether an app signed anyone
in or not. As a module its tables come where it's composed and its Host side where it's served, through the seams every
extraction uses.
