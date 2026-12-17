---
bump: major
---

## Upgrading
- **A Host activates and maps the Host sides it references through its generated `AddLeveeHost` and `MapLeveeHost`:**
  `builder.Services.AddLeveeIdentity(configuration, environment, o => …)` becomes
  `builder.AddLeveeHost(host => host.Identity(o => …, auth => auth.AddGoogle(…)))`; `.AddLeveeApiKeys()` becomes `o.ApiKeys()`
  (`o.ApiKeys(asDefault: true)` where Levee.Identity isn't served and keys are the default scheme); each
  `app.MapLeveeWebhook<TSource>(pattern[, root])` becomes `o.Webhook<TSource>(pattern[, root])`; and `app.MapLeveeIdentity()`
  becomes `app.MapLeveeHost()`, after `UseAuthentication()` and `UseAuthorization()`. A Host that keeps a side's own call fails
  the build with where its choices go (LEVEE196). A worker or a Tool that references no Host side, or a Tool that references
  Identity's for `LeveeIdentitySetup`, changes nothing.
- **A drain names its login, and the Tool grants the drains the app declares:** `d.DataSource = _ => LeveeDataSource.Create(configuration,
  environment, "drain")` becomes `d.Login = "drain"`. In the Tool, call the Composition's registration on a collection of its own as
  a Host does (`var registered = new ServiceCollection(); registered.Add<YourApp>(configuration, environment);`), and replace
  `LeveeSchema.DrainGrants(drain)` with `LeveeSchema.Drains(roles)`, the roles the settings give each login of
  `LeveeOwnerPlan.Of(registered).DrainLogins`, in the grants' transaction after `LeveeSchema.Grants`. An app with no Composition
  keeps its drains' grants by hand, or moves its registration into one. Its first run reads the drains an earlier release granted, and a role no drain names any
  longer loses what a drain's grants gave it. A login left in the settings grants nothing. A drain kept on a connection string or a
  data source of its own is granted by the owner by hand, as before. `dotnet levee dev` grants and takes back no drain itself any
  longer, since a reference to `Levee.Events` declares none and which drains the app declares is the Tool's to read: a Host
  that declares a drain doesn't start until the Tool grants it, and a drain granted before is left as it is.
- **A module's sender is granted its deliveries by the module:** the policy arms
  `("<your-access>", { Subject: InvitationSender.Subject, Kind: SubjectKind.System }) => null` and the same for `WebhookSender` are no
  longer what grants them; the module grants each sender the delivery operations configured for it (`ModuleGranted`) and refuses it
  anything else, whatever the policy grants by kind. Keep the `_ when request.ModuleGranted => null` arm, and take the sender arms
  out (they grant nothing more now); refuse a delivery in an arm above to veto it. A delivery's handler that sends another of the
  app's operations as the sender (`context.Principal`) is refused it now (`access.not_granted`): send that operation as the platform
  where the app composes, behind an interface the handler takes, which a Composition class implements by sending through the
  `Dispatcher` as `new SystemPrincipal("<your-sender>")` (a handler making it fails the build, LEVEE021), and the policy grants
  that subject the operation.

## Levee
- **`LeveeOwnerPlan`:** what the owner grants for the modules an app composes, read from the registration its Hosts compose with
  (`LeveeOwnerPlan.Of(services)`): each drain's login.
- **A module's sender** runs the operations its module declared for it alone, granted them as a module grants.

## Levee.Events
- **`DrainOptions.Login`:** a drain's role by its login, its data source made as every login's is, and what the Tool grants.

## Levee.EntityFrameworkCore
- **`LeveeSchema.Drains(roles)`:** every declared drain's role granted, and what a drain's grants gave a role no drain names any
  longer taken back, nothing else of it touched; a database an earlier release granted read for its drains the first time.

## Levee.Testing
- **`LeveePostgresOptions.Plan`:** the drains' roles made and granted from the app's owner plan, as its Tool grants them.

## Levee.Analyzers
- **Generated `AddLeveeHost` and `MapLeveeHost`** in a Host that references a module's Host side; **LEVEE196** holds a Host to
  them and refuses a side's own `Add…`/`Map…` beside them.

## Levee.Cli
- **`dotnet levee new --composition`**'s Tool calls the Composition's registration to read the drains it declares, and grants each
  declared drain's role.
- **`dotnet levee dev`** grants the drains only as the Tool does and takes none back, and holds a kept database's other drain
  roles to the Hosts' unless the Tool's `LeveeSchema.Drains` recorded them as declared, which takes back a role the app no
  longer declares itself. What the Tool granted is read from the database its run left, never from the Tool's source.

## Docs
- [A module of Levee's own](docs/modules.md#a-module-of-levees-own), LEVEE196, and
  [the decision](docs/decisions/a-module-composed-by-its-references.md), built.
