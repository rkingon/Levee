---
status: built
release: 0.0.1-alpha.6.1
from: the maintainer
---

# No setting read by name: the app's settings declared as a schema, and a start refused naming everything missing

Built: a record marked `[Settings("Acme")]` is its schema, `AcmeSettings(Uri Url, [property: Secret] string Key, int?
Region)`: each parameter the key `Acme:Url` (`Acme__Url` in the environment), required unless it's nullable or has a
default, converted to its type. The project's generated registration binds it and registers it as itself, so a handler
or an adapter takes the record by constructor. A Host's start checks every record with every port's setting, before
anything listens, and refuses with one message naming each key that's unset or doesn't convert, in both its forms, then
`Fix:`; a Host built but never started checks them before its first operation. A `[Secret]` is never printed: the
record's printing is generated with it left out (so a record holding one is `partial`, with no `ToString` of its own), a
message never shows its value, a secret has no default and no second name (a parameter differing by case, a port's
setting), and a project whose `appsettings*.json` sets one fails its build (LEVEE037), `appsettings.Development.json`
and a test's too.
An adapter's record names its adapter (`Adapter = typeof(AcmeShippingRates)`) and is asked for only where its port's
setting chose it. LEVEE120 holds the shape, and LEVEE039 refuses a setting read by name (the configuration's indexer,
`GetValue`, a section's `Bind`, `GetConnectionString`, an environment variable) everywhere but where the app composes: an
`[AdapterSetup]`, and in a Composition, Host or Tool its entry point and the methods that take a builder or the service
collection, never a request's callback. A Web, a Client and a Projection have no settings records yet (no generated
registration, or none a Host is sure to call), so they aren't held to it: open. Where values come from is .NET's configuration providers (the environment,
Azure Key Vault's, AWS Secrets Manager's): Levee adds no secret-store port.

**Why:** an adapter read each key where it was first used (`configuration["Acme:Key"] ?? throw`, the scaffold's own
shape), so a deployment missing three found them at three first calls, one at a time, after its rollout looked healthy,
as a database start didn't check once did ([the database at start](database-checked-at-the-hosts-start.md)).
Settings were already a record Composition binds ([`IOptions` in Application](no-ioptions-or-memorycache-in-application.md)),
but each app bound it by hand and nothing held a required key to being set. A record is already how Levee declares a
schema ([the contract language](a-closed-contract-language.md), a vendor's body): its parameters and their nullability,
so no second schema (a validator, `[Required]`) drifts from it. Reading a store is an adapter's job that .NET's
configuration providers already do, chosen per deployment, so a port of Levee's would wrap them and add nothing.
The boundary of LEVEE039 is composing, not a role or `static`: a hosted service's member or a route's callback runs once
the app serves, where a read by name is the same arbitrary key a handler's would be, while an adapter's setup, a
`Program` and what takes the builder are where the configuration is what's wired (a provider's options, a connection
string handed to a data source). Development's file is held too: committed, a sandbox key is still a credential in every clone, and `dotnet user-secrets`
is .NET's place for one developer's. A Tool checks only its own records as it composes, and the rest as it resolves
them, so one reusing the app's composition needn't set what it never uses, as with [its ports](tool-reuses-the-apps-composition.md).
A record is bound once, so a changed value takes a restart, as nothing like `IOptionsMonitor` reaches Application. What
Levee prints of settings (a record, a refusal) never holds a secret; `IConfigurationRoot.GetDebugView()` prints every
provider's raw values, and is the app's not to log.
