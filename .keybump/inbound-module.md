---
bump: major
---

## Upgrading
- **A vendor's deliveries are a module of Levee's own, `Levee.Inbound`:** an app with a source (`AddLeveeInbound`) references
  it from the Adapter project that declares its context, `<PackageReference Include="Levee.Inbound" />` (LEVEE210 names the
  project), and each Host that maps a webhook references `Levee.Inbound.Host` too, where `MapLeveeWebhook<TSource>` is now,
  namespace `Levee.AspNetCore` kept (LEVEE198 holds the module composed). Nothing else in the app changes: its sources, hooks,
  polls, sockets and routes are written as they were
  ([A vendor's deliveries as a module](docs/decisions/a-vendors-deliveries-as-a-module.md); [deploying](docs/deploying.md#from-016-to-017)).
- **The owner installs it, every deploy, in this order:** core's upgrade (a migration calling
  `migrationBuilder.UpgradeLeveeSchema()` of this release), then `LeveeSchema.Modules(LeveeComposition.Modules)`, then the
  grants, as `dotnet levee new`'s Tool runs them ([from 0.16 to 0.17](docs/deploying.md#from-016-to-017)). Its install takes over the inbox, its decisions, the polls' cursors and the
  sockets' claims with every row, and the jobs keep their kinds: a delivery in the middle of its processing is finished by
  its next attempt, a poll resumes at its cursor, a socket's next holder takes over its claim and its cursor.
- **Until the module is installed and granted, a Host with a source doesn't start**, naming the fix; one that composes no
  module doesn't start either, naming the reference. `LeveeSchema.Upgrade` no longer makes the inbox, and
  `LeveeSchema.Grants` grants its functions only where the module is installed, so an installation from before 0.17.0 that
  doesn't compose the module keeps its rows and its app role no longer runs them. A module installed and later dropped is
  left as it was, its functions still granted, as Levee drops nothing ([deploying](docs/deploying.md#from-016-to-017)).
- **A test's database installs it too:** `Modules = LeveeComposition.Modules` on `LeveePostgresOptions`; a faked wire or socket
  driving a poll or a hold in a test root that doesn't compose the module is refused with the reference ([deploying](docs/deploying.md#from-016-to-017)).

## Levee.Inbound
- **New:** the inbox, its polls and held sockets, each delivery's processing and replay, their tables, functions, jobs and
  start checks, composed by one reference from the project that declares the app's context.

## Levee.Inbound.Host
- **New:** `MapLeveeWebhook<TSource>(pattern)` and `(pattern, root)`, moved from Levee.AspNetCore, namespace `Levee.AspNetCore` kept.

## Levee
- **A Host with an inbound source and no inbound module doesn't start;** `IInboundDeliveries` resolves without it, refused
  as it's called, with the reference.
- **A root held by holder (`EnableScopeHolderIsolation`) binds its delivery to the holder of the row it names**
  ([a vendor's delivery bound to a held root](docs/decisions/a-vendors-delivery-bound-to-a-held-root.md)); one held on a
  partition's table is refused at start.

## Levee.AspNetCore
- **`MapLeveeWebhook<TSource>` moved to `Levee.Inbound.Host`.**

## Levee.EntityFrameworkCore
- **`LeveeSchema.Upgrade` no longer makes the inbox, and `LeveeSchema.Grants` no longer grants its functions:** the inbound
  module does both.

## Levee.Oxbow
- **`AddLeveeJobs` registers no inbound worker or schedule of its own:** the inbound module's, wherever it's composed.

## Docs
- **[A vendor's deliveries as a module of Levee's own](docs/decisions/a-vendors-deliveries-as-a-module.md)**, with what binding
  a delivery to a held root takes next.
