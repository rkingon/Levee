# Changelog

## 0.8.0 (2026-12-06)

When an app signs people in, who they are and where they belong is Levee's. `Levee.Identity` composes ASP.NET Core
Identity and OpenIddict into the Host: the sign-in methods an app declares (passkeys, email and SMS codes, passwords,
external logins), a guest who becomes a member, API keys, client credentials, introspection and the device grant. Every
credential that isn't a person is held to the access words it was issued. Membership is Levee's table, read by row-level
security and the dispatcher alike: a person founds a tenant, invites by address, and a member removed is out on their
next request. `Levee.Web` keeps a session's tokens, refreshed once and revoked on sign-out. An app that signs no one in
pays for none of it. Around it: what the catalog declares, a test asserts (LEVEE127); a component's images are typed
members; `dotnet levee dev` makes the roles the Hosts name and finds the app from its solution; and deploying is a guide.

**Upgrading:**

- **Run `UpgradeLeveeSchema` and the grants:** a member's operation, a founding and an invitation are refused until the
  installation keeps memberships and invitations.
  An `IJobPrincipals` restores a member's job as the member (`job.Member`), or it's cancelled.
- **The app is its solution:** every CLI command reads the app's projects from the `.slnx` at its root, so a project it
  doesn't list is no part of the app: `dotnet sln add` one `dev`, `diff` or a `generate` should find
  ([the decision](docs/decisions/the-app-is-its-solution.md)).
- **A Tool scaffolded before reads its settings only from where it's run:** to read its `appsettings.json` and
  `appsettings.Development.json` wherever it runs (a deploy, a shell), add
  `<None Update="appsettings*.json" CopyToOutputDirectory="PreserveNewest" />` to its project and build its host with
  `Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args, ContentRootPath = AppContext.BaseDirectory })`.
  `dotnet levee dev` now runs it from its own directory, so under `dev` its settings are read either way.
- **An app scaffolded before has no EF design package:** `dotnet add src/<YourApp>.Adapters package Microsoft.EntityFrameworkCore.Design --version 10.0.15`
  (`PrivateAssets="all"`), since an unpinned one resolves a release `net10.0` can't run.
- **An image in a folder with a `.razor` component is now that component's:** the web's `vite build` (so
  `dotnet publish`) encodes it with sharp, so a web whose components' folders hold images adds it,
  `pnpm add -D sharp` in its `ui/`; an `<img src>` in a component naming a file beside it by a relative path is
  LEVEE042, its fix `<Picture Image="@<YourComponent>.Images.<YourImage>" Alt="<YourAltText>" />`, and an image the page
  loads as it is moves to `wwwroot`.
- **`dotnet levee dev` makes the roles the Hosts name:** a Host whose `Postgres:Logins:app:Username` (or `jobs`) names a
  role other than `app` (or `jobs`) is now given that role, and the database dev kept, granted to `app` and `jobs`, is
  refused: run `dotnet levee dev --reset-database` once.
- **A Test project that references Levee.Testing fails the build naming each declared outcome no test asserts
  (LEVEE127):** send each operation the app declares through the dispatcher, internal ones too; assert each declared code
  with `Outcomes.Failed(result, ErrorKind.<YourKind>, "<code>")` on its send's result; answer each status a vendor action
  maps on its wire. A Test project beside the app's own (its unit tests) sets `<LeveeSecondaryTests>true</LeveeSecondaryTests>`.
- **A Host's `catalog.json` records what the app's tests assert:** run `dotnet levee catalog --write` once the tests pass
  the build, and commit it.
- **A wire made where `AddLeveeOperations` is chained in a Test project that composes itself isn't seen:** build the
  `ServiceCollection`, call `services.AddLeveeOperations(configuration);` on a line of its own, then
  `AddLeveeVendorWire`, as `generate adapter` now writes it.
- **An app that wired ASP.NET Core Identity and OpenIddict itself** moves to `AddLeveeIdentity`: its tables into the
  `identity` schema, Levee's initial migrations recorded as applied, its principals marked `[SignedIn]`
  ([adopting an existing installation](docs/sign-in.md#adopting-an-existing-installation)). An adapter that called
  `UserManager` (as the sign-in guide had it) fails the build (LEVEE043): adding someone to a tenant is `IMemberships`.
- **`AddLeveeIdentity` signs in people only by the methods it declares:** add `o => o.SignIn.Passwords()` (and whatever
  else the app supports) to keep a password sign-in; with none declared, the provider signs in clients alone. Identity's
  default UI is gone: a page of the app's own at `Areas/Identity/Pages/Account/*.cshtml` overrides Levee's, posting to its
  handlers ([the pages](docs/sign-in.md#the-pages)).

### Levee
- **A subject in many scopes:** `LeveeOptions.Membership(m => m.Role(...))` declares the roles and the access words each
  grants, the first the top one; an `IMemberPrincipal` runs a partition's operation only as a member there whose role grants
  it (`scope.member`, `scope.role`), with no admission of the app's and never across every scope; `context.Role` is its
  role ([Security](docs/security.md#a-subject-in-many-scopes)).
- **`IMemberships`:** `GrantAsync`, `RevokeAsync`, `ListAsync` in the partition's own write, so a membership commits with
  it, and no change leaves a partition without its top role (`scope.last_owner`); `MineAsync` lists the caller's own
  partitions from an unscoped read, never cached.
- **`JobPrincipal.Member`:** a member's job or process is restored as the member and pinned again as it runs.
- **`IApiKeys`:** a scope's API keys, issued and revoked in the scope's own write and listed from its reads: bound to the
  full scope key (mode and all), limited to the access words they're issued, answered once and kept as a SHA-256 hash; a
  key is issued only words some operation declares (`access.unknown`) and its issuer holds (`access.beyond_issuer`)
  ([Sign-in](docs/sign-in.md#api-keys), [built](docs/decisions/api-keys-built.md)).
- **A credential's access words, held by the dispatcher:** a caller that's an `IAccessLimitedPrincipal` (an API key, a
  registered client) runs only operations whose access it was given (`access.not_granted`), and, scoped, only in its own
  scope key whole or in no scope (`scope.violation`), whatever the policy grants. A job or a process it enqueues keeps the
  limit and runs held to it ([decision](docs/decisions/a-credential-held-to-its-access-words.md)).
- **`[SignedIn(Caller.Guest)]` and `IGuestPrincipal`:** a guest the provider started, `(string Subject, string ScopeKey)`,
  its scope its own subject; the dispatcher holds a guest and its jobs and processes to that partition whatever the policy
  grants (`scope.guest`), and `JobPrincipal.Guest` says a job was a guest's ([guests](docs/sign-in.md#guests)).
- **`LeveeMaps`, `LeveeSent`, `LeveeAsserted` and `LeveeAnswered`:** what the generator publishes on an adapter's and a
  test project's assembly, for the catalog to read from the build; never written by hand.
- **`[SignedIn(Caller.Person | Client | Platform)]`** on the app's principal records: the mapping from a token's claims
  (`LeveeClaims`) to them is generated, `LeveeSignIn.Principal(user)`, and a token it can't map is no one's.
- **A person founds a tenant:** `[Operation(..., Effects = Effects.Write, Joins = Join.Found)]` on the app's founding write,
  an `IScopedOperation` keyed by the new partition: its caller becomes the top role as the unit of work opens, in the same
  transaction as the write, and a partition with a member or an audited write is `scope.taken`
  ([Security](docs/security.md#a-tenant-founded-by-a-person)).
- **Invitations by address:** `IInvitations` (`InviteAsync`, `RevokeAsync`, `ListAsync` in the tenant; `MineAsync`,
  `DeclineAsync` the invitee's own), never granting more than the inviter holds (`access.beyond_issuer`); accepted by the
  invitee's write, `Joins = Join.Invited`, matched against their verified addresses (`IVerifiedAddresses`), else
  `scope.uninvited`. `MembershipRoles.Invitations(...)` names the app's operation that emails one, enqueued as a job with
  it ([Security](docs/security.md#an-invitation-by-address)).
- **`device.denied` and `device.expired`:** what `LeveeDeviceSignIn` answers a device whose person denied it, or whose code
  expired unanswered ([error codes](docs/reference/errors.md)).

### Levee.EntityFrameworkCore
- **`levee_membership`, read by row-level security too:** a member's transaction is pinned to its membership as it opens;
  one the dispatcher didn't pin reads no partition's rows. Reached through Levee's functions alone; changes take the
  partition's turn. `LeveeOwner.GrantMembershipAsync` seeds a partition's first owner from a Tool, keeping one already there.
- **The key table, `levee_api_key`,** made by `LeveeSchema.Create` and `Upgrade`, reached by the app's role through Levee's
  functions alone; a key's last use recorded once an hour at most.
- **Expired idempotency keys swept by Levee's jobs:** the sweep of processes' keys Oxbow already runs every ten minutes
  removes every key past its lifetime too, in every scope: no new job kind or grant, active once the owner upgrades
  Levee's schema (`UpgradeLeveeSchema`). `LeveeSchema.SweepExpiredKeys()` stays for an app whose processes work no
  queue ([its decision](docs/decisions/expired-keys-swept-by-levees-jobs.md)).
- **`levee_invitation`, and joining under the partition's turn:** founding and accepting run as the unit of work opens,
  pinned before anything reads; reached through Levee's functions alone. An invitation ended or expired 30 days is swept in
  batches.

### Levee.AspNetCore
- **`.AddLeveeApiKeys()`** on the Host's authentication: a bearer token shaped as a key (`lvk_...`) is resolved in a
  read-only unit of Levee's own into Levee's claims, so `LeveeSignIn.Principal` makes the app's
  `[SignedIn(Caller.Client)]` record from it. With Levee.Identity, on the builder `AddLeveeIdentity` answers; without it,
  `AddAuthentication(LeveeApiKeys.Scheme).AddLeveeApiKeys()`. A stream opened with a key ends once it's revoked.
- **A credential presented that doesn't hold is 401 on every route**, an operation anyone may call included: a key unknown,
  revoked or expired, a token that doesn't verify, never answered as no one
  ([decision](docs/decisions/a-refused-credential-is-no-ones.md)).

### Levee.Identity
- **`ScopedClientAsync` and `PlatformClientAsync` take the access words** the client is registered for; its token carries
  them as `levee_access` claims, never as OAuth scopes. Registered clients may revoke their tokens.
- **The device authorization grant:** `connect/device`, and `/Identity/Account/Device`, where a person signed in however the
  app signs people in allows or denies a device, on the sign-in pages' layout (`_LeveeIdentityLayout`); a device is
  registered with `LeveeIdentitySetup.DeviceClientAsync`, its token the person's, kept going by refresh tokens
  ([Sign-in](docs/sign-in.md#a-device), [built](docs/decisions/device-authorization-grant.md)).
- **A guest who becomes a member:** `o.SignIn.Guests(promotion => new <YourKeepGuestWork>(promotion.Partition, promotion.Member))`;
  a web's guest is started with no page, and verifying promotes it in place or merges it into the account it signs into,
  the app's internal operation sent once in the guest's partition before the member's cookie is issued, resumed by the
  sweep after a stop; a few guests an hour per client address, an unused one removed after `GuestLifetime`
  ([decided](docs/decisions/a-guest-who-becomes-a-member.md)).
- **One-time codes by email and text:** `EmailCodes(code => new <YourSend>(code.Address, code.Code))`, `SmsCodes(...)`:
  six digits, single use, ten minutes, five tries, counted towards lockout, a few an hour per address and per client
  address, kept as a keyed HMAC in `identity.levee_sign_in_codes`; sent by the app's own internal operation as the system,
  the code a `[Secret]` member alone; an operation that doesn't fit refuses the Host's start
  ([one-time codes](docs/sign-in.md#one-time-codes), [decided](docs/decisions/one-time-codes.md)).
- **The provider's sweep:** every ten minutes, on one replica at a time, as the identity role: spent codes, unused guests,
  unfinished promotions, OpenIddict's expired tokens ([the sweep](docs/sign-in.md#the-providers-sweep)).
- **Passkeys, first-class:** `o.SignIn.Passkeys()` offers a passkey first on the sign-in page, makes accounts with one on
  Register, and adds and removes them on the Passkeys page, the account's last way in kept
  ([sign-in methods](docs/sign-in.md#sign-in-methods), [decided](docs/decisions/passkeys-first-class.md)).
- **Sign-in composed, not assembled:** `builder.Services.AddLeveeIdentity(configuration, environment)` and
  `app.MapLeveeIdentity()` compose ASP.NET Core Identity (users, hashing and rehash, lockout on, every wrong password
  counted, two-factor, passkeys' storage, external logins) and OpenIddict (authorization code with PKCE, refresh, client
  credentials, end session, revocation) the same way in every app, their tables two stores of Levee's in the `identity`
  schema on a role of their own (`Postgres:Logins:identity`); an operation's caller is the bearer token, never a cookie
  ([Sign-in](docs/sign-in.md)).
- **`LeveeIdentitySetup`:** the Tool's owner work every deploy: the libraries' migrations as Levee ships them, the identity
  role's grants (its schema alone), and the clients: a web, a tenant's server bound to one scope key, the platform's own.
- **Sign-in methods, declared:** `o.SignIn.Passkeys()`, `.EmailCodes(...)`, `.SmsCodes(...)`, `.Passwords(secondFactor)`,
  `.ExternalLogins()`; each composes its pages, handlers and token providers, and an undeclared one has none and stores
  nothing: with passwords undeclared, no password's hash is ever stored or honored
  ([sign-in methods](docs/sign-in.md#sign-in-methods), [decided](docs/decisions/sign-in-methods-declared.md)).
- **Levee's own sign-in pages:** Login (the declared methods, a passkey first), Code, Register, Passkeys, Password,
  ExternalLogin, Logout, Lockout, AccessDenied, sharing `Areas/Identity/Pages/Shared/_LeveeIdentityLayout.cshtml`; antiforgery on every
  form, no account enumeration.
- **A password's second factor:** `Passwords(secondFactor: true)` follows a correct password with a declared code; a
  forgotten password is a code's sign-in and a new password set within ten minutes of it
  ([held: authenticator apps](docs/decisions/authenticator-app-codes-held.md)).
- **A confirmed address names one account:** an address is kept only once a code confirms it, and the database holds one
  account to each.
- **Revoking a session's refresh token revokes the session**, every refresh token under it; a guest's token is refused at
  once once the guest is promoted or merged.
- **`IVerifiedAddresses`:** a person's confirmed email and phone number, never one given and not proved
  ([Sign-in](docs/sign-in.md#an-invitations-first-sign-in)).
- **Token introspection, `connect/introspect`:** a resource server registered with `LeveeIdentitySetup.ResourceServerAsync`
  checks any access token the Host issued, told Levee's claims alone; anything else is `active: false` and nothing more;
  each resource server at a bounded rate, 429 past it ([Sign-in](docs/sign-in.md#resource-servers),
  [built](docs/decisions/token-introspection-for-resource-servers.md)).
- **A refresh token is honored again for thirty seconds after its first use**, so two replicas of a web refreshing one
  session at once both keep it; later, it's a replay that revokes the session
  ([revoking](docs/sign-in.md#revoking-and-whats-immediate)).
- **`levee_caller` in a person's and a guest's identity token**, which a web's cookie keeps.
- **A web's sign-out no longer asks again:** the ID token it sends names who's signing out, for that web, even once the web
  revoked the session first.
- **A device's code guessed past its tries is never looked up:** the page's limit is counted before the provider reads it.

### Levee.Client
- **`LeveeDeviceSignIn`:** a device's side of the device authorization grant: `StartAsync` (the code and the address to
  show), `WaitAsync` (polling as RFC 8628 paces it, to the person's tokens) and `RefreshAsync`, asking for `offline_access`
  ([a device](docs/sign-in.md#a-device)).

### Levee.Web
- **A component's images are the component's:** an image beside a `.razor` component (PNG, JPEG, WebP, GIF, SVG) gets a
  member on every component in its folder, `TicketCard.Images.EmptyState` (a `ComponentImage`: its key and intrinsic
  size, read from its header as the web builds), so one renamed or removed fails the build where it's used.
  `<Picture Image="@TicketCard.Images.EmptyState" Alt="..." />` renders it as a `<picture>`: AVIF and WebP at the widths
  up to its own, `sizes` (`Sizes`, the page's width by default), and an `<img>` with its `width` and `height`, lazy unless
  `Priority`. Levee's Vite plugin builds each image into hashed files listed in `.vite/images.json`, and serves it as it
  is in development; a shared Web project's images reach every web that references it, as its elements do. Outside
  Development a web starts only with every image its components show built and deployed
  ([guide](docs/web.md#a-components-images), [its decision](docs/decisions/a-components-images-are-the-components.md)).
- **One refresh per session, however many requests ask at once:** requests presenting the same refresh token share one
  call to the provider and its answer for thirty seconds; a replica refused at the same instant asks once more, which the
  provider's reuse leeway honors. A token is refreshed in the last quarter of its lifetime, at most its last minute
  ([held across requests and replicas](docs/decisions/a-webs-refresh-held-across-requests-and-replicas.md)).
- **A session that ends is never sent on as no one:** a refresh refused twice, or a cookie that no longer holds, answers
  its request as signed out before anything of the app's runs: a page sent to sign in again and back, htmx told to reload
  (401 `unauthenticated`), anything else 401 ([signing in](docs/web.md#signing-in)).
- **`AddLeveeSignIn` takes an http provider in Development**, as `dotnet levee dev` serves the Host, and only there.
- **`User.LeveeCaller()`:** `Caller.Person` or `Caller.Guest` from the web's own cookie, to render a guest's page with no
  call to the platform ([decided](docs/decisions/a-web-tells-a-guest-from-a-person.md)).
- **The session's tokens kept:** `AddAuthentication().AddLeveeSignIn(configuration)` composes the web's cookie over OpenID
  Connect, refreshing the access token as the session goes on (`Recheck`, five minutes, or near its expiry) and ending the
  session when a refresh is refused; `MapLeveeSignIn()` maps `POST /_levee/sign-out`, revoking the session at the provider;
  and `GET /_levee/guest?returnUrl=`, a link that starts a guest's session (`LeveeSignIn.SignInAsGuest(returnUrl)` from an
  endpoint of the app's own) ([signing in](docs/web.md#signing-in),
  [decided](docs/decisions/session-tokens-kept-by-levee-web.md)).

### Levee.Cli
- **`dotnet levee dev tool -- <args>`:** the app's Tool run as `dev` runs it, against the database dev made, as its
  owner with the Hosts' logins, in Development, passed what follows `--`; refused, with `dotnet levee dev` as the fix,
  until dev has set that database up ([in development](docs/postgres.md#in-development),
  [the decision](docs/decisions/dev-tool-runs-the-tool-as-dev-does.md)).
- **Under `dotnet levee dev` the Tool reads its own settings and is heard:** it runs from its project directory, each
  line it writes shown as `Tool | ...`, and dev's Postgres line names the owner (`postgres`, password `levee`).
- **Every command finds the app from its solution:** `dev`, `diff`, `catalog`, `check` and each `generate` read the
  projects the app's solution lists, never every project under it; several Tools in it are refused when `dev` would run
  one ([the CLI](docs/reference/cli.md)).
- **`dotnet levee new` writes into a directory in use:** a repository with its README, `.git`, `.gitignore` (which gains
  the app's lines) and `nuget.config` (which gains the app's source beside its own) is written into; every file that
  collides is named and nothing is written ([the decision](docs/decisions/new-writes-into-a-repository.md)).
- **The scaffold pins `Microsoft.EntityFrameworkCore.Design`:** referenced by Adapters (`PrivateAssets="all"`) at the EF
  Core Levee is built on, so `dotnet ef migrations add` works as [Migrations](docs/postgres.md#migrations) writes it;
  the scaffold's Tool keeps its settings beside its build.
- **`dotnet levee dev` makes the app's roles as the Hosts name them:** `Postgres:Logins:app:Username` and
  `Postgres:Logins:jobs:Username`, wherever dev reads a Host's settings; a Host naming none takes them, `app` and `jobs`
  where none does, and Hosts that disagree refuse the run. The Tool is given the same keys beside the owner's; a Tool
  that calls `LeveeSchema.Grants` is the one that grants, and dev's grant steps aside; a kept database granted to other
  roles is refused, with `--reset-database` as the fix ([in development](docs/postgres.md#in-development),
  [its decision](docs/decisions/dev-makes-the-roles-the-hosts-name.md)).
- **`catalog`, `diff` and `check` read what the app's Test projects assert** of a Host's, a Tool's or a Composition's
  catalog, under `tested`; `diff` lists each outcome no test asserts now, as one did, apart, and fails.
- **`generate operation` writes a pipeline test that sends the operation and asserts each code it declares**, red until
  written; `--subscription --errors` is refused.
- **`dotnet levee dev` makes sign-in's role** for a Host that references Levee.Identity
  (`Postgres:Logins:identity:Username`, `identity` where none names one), gives it and the Tool its login, and grants it
  the store unless the Tool does.
- **`dotnet levee diff`** reports a change of an operation's `Joins` as breaking.
- **`generate web` for a Host that signs people in with Levee.Identity** writes `AddLeveeSignIn` and `MapLeveeSignIn` in
  every environment, and a test signed in with `LeveeWebSession`.
- **`generate web` writes `AddLeveeSignIn` and `MapLeveeSignIn`** outside Development, beside Development's own sign-in.

### Levee.Testing
- **`Outcomes.Failed(result, kind, code)`:** asserts a send failed with its kind and code, returning the error.
- **`InboundCallers.InScope(...)` and `InboundCallers.UnderParent(...)`:** the callers a webhook's delivery runs as, for a
  test that sends its operation as the connection would.
- **`LeveeWebSession.CookieAsync(web.Services, accessToken, claims)`:** the cookie a web's `AddLeveeSignIn` would have set,
  for a web's test with no provider; each platform call forwards its token
  ([decided](docs/decisions/a-webs-test-signed-in-as-its-provider-would.md)).

### Levee.Analyzers
- **LEVEE113** credits a grant to an `IMemberPrincipal` by its kind, as it does a caller held to a parent; **LEVEE041** reads
  `context.Role` as reading the caller; **LEVEE004** refuses the app's SQL setting `levee.member` or calling Levee's membership
  functions.
- **LEVEE044's fix is `internal` in Composition:** the record it shows compiles where Composition's rules (LEVEE014) hold
  it; `public` in a Host with no Composition, for its tests.
- **LEVEE042, a component's image is shown through its member:** an `<img src>` naming an image beside its component by
  hand, a `ComponentImage` made in code, and an image no member can name (two files making one name, a name with no
  letter or digit) are refused, each with its `Fix:` ([the rule](docs/rules.md#levee042-a-components-image-is-shown-through-its-member)).
- **[LEVEE044](docs/rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes)** holds a
  client's record to `(string Subject, string ScopeKey, IReadOnlySet<string> Access)` and the platform's to
  `(string Subject, IReadOnlySet<string> Access)`, each an `IAccessLimitedPrincipal` whose `Access` is the positional
  parameter's own property.
- **[LEVEE044](docs/rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes)** holds a
  guest's record to its shape, an `IGuestPrincipal`, and the generated mapping honors a guest's token only for its own scope.
- **LEVEE127, what the catalog declares, a test asserts:** read from what a test method runs: the operation written at a
  dispatcher's send, the code `Outcomes.Failed` asserts on that send's result, the status answered on the wire
  `AddLeveeVendorWire` returned.
- **LEVEE128, a code is asserted on the send that answered it:** `Outcomes.Failed` on a result no send in the test answered,
  or with a code that isn't a constant, counts for no operation and is refused.
- **What a test asserts, and the statuses each vendor action maps, are published on the assembly** for the catalog, and
  written by hand are refused (LEVEE020).
- **[LEVEE043](docs/rules.md#levee043-sign-in-is-the-hosts):** Identity's and OpenIddict's managers and stores, held where an
  operation runs, fail the build.
- **[LEVEE044](docs/rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes):** a
  `[SignedIn]` record of the wrong shape, two of a kind, or outside where the app composes.
- **LEVEE018** holds `LeveeIdentitySetup` to a Tool, as `LeveeOwner` is.
- **LEVEE129:** a partition is joined in its own write, an `IScopedOperation` with `Effects.Write`; **LEVEE004** refuses the
  app's SQL setting `levee.joining` or calling Levee's invitation functions.

### Docs
- **[A subject in many scopes](docs/security.md#a-subject-in-many-scopes)**
  ([built](docs/decisions/a-subject-in-many-scopes.md)); [writes at a parent's level](docs/decisions/a-scope-at-the-parent-level.md)
  settled by membership.
- **Where sign-in's pieces go beside Composition:** the `[SignedIn]` records, internal, with `AddLeveeOperations` and
  the policy in Composition; `AddLeveeIdentity` and the mapping in the Host ([Sign-in](docs/sign-in.md#you-write)).
- **The Tool's Development settings:** the web client's id, secret and redirects in the Tool's
  `appsettings.Development.json` ([Clients](docs/sign-in.md#clients)).
- **A sign-in code's address is `[Personal]`:** the audit never keeps it as written.
- **No password asked for, no hash stored:** the store's `PasswordHash` column is the same in every app, and null for an
  account made without one ([Sign-in](docs/sign-in.md#levee-decides)).
- **Deploying:** a worker that runs jobs is upgraded before the Hosts that issue keys or register clients with access, so
  no worker from before runs a limited caller's job without its limit.
- **[What the catalog declares, a test asserts](docs/testing.md#what-the-catalog-declares-a-test-asserts)**, and
  LEVEE127 and LEVEE128 in [the rules](docs/rules.md#levee127-what-the-catalog-declares-a-test-asserts).
- **[Sign-in](docs/sign-in.md)** rewritten around Levee.Identity, an external provider kept as the other choice
  ([built](docs/decisions/sign-in-composed-by-levee.md),
  [client credentials](docs/decisions/client-credentials-through-the-identity-provider.md)).
- **[A tenant founded by a person](docs/security.md#a-tenant-founded-by-a-person)**
  ([built](docs/decisions/a-person-founds-a-tenant.md)), **[an invitation by address](docs/security.md#an-invitation-by-address)**
  ([built](docs/decisions/an-invitation-by-address.md)); [who the caller is](docs/security.md#who-the-caller-is)
  ([held](docs/decisions/who-the-caller-is.md)).
- **The docs' mail names its recipient:** a sign-in code's and an invitation's email are sent to the address they carry
  ([Sign-in](docs/sign-in.md#you-write)).
- **Webs' signing in:** the callback and signed-out addresses a web is registered with, what an app with a web changes
  when it adds Levee.Identity, and how a web's test signs in ([signing in](docs/web.md#signing-in)).
- **A seed is the Tool's:** dev runs the Tool as the owner every run with no verb, so a Tool's run without one migrates
  and, in Development, seeds; dev has no seed step ([in development](docs/postgres.md#in-development),
  [held](docs/decisions/a-seed-is-the-tools.md)).
- **[Deploying](docs/deploying.md):** a guide, not a generated image: untrimmed, the Tool's migration a release task
  before the Hosts roll and its failure the rollout's stop, the database's CA in the image, a writable `TMPDIR` under a
  read-only root, one key ring every replica shares. A generated image ([declined](docs/decisions/a-generated-image.md))
  and `check` scanning published output ([declined](docs/decisions/check-scans-published-output.md)) aren't Levee's.
- **Dev provisions no second store:** `[Cached]` holds without a shared store; an app's own comes up as its compose
  service, its endpoint in the Hosts' `appsettings.Development.json`, then `dotnet levee dev`
  ([caching in development](docs/caching.md#in-development), [declined](docs/decisions/dev-provisions-no-second-store.md)).
- **Every open decision decided:** each is slotted into 0.9.0, held or declined, with why. The correctness gaps audits
  and trials found (nullability inside a result's collections, a retired name in what a process keeps, writes past the
  unit of work held to the version, a vendor key made where it's sent, a link's token checked by its handler, and the
  rest) are 0.9.0's, under a section of their own; the feature requests are held, each with what the app writes today and
  what reopens it; reserving the `Levee.` package prefix is held as the maintainer's account action, not a release's;
  Oxbow's client-only mode and its control messages are declined, Oxbow's to change.
- **[The roadmap](docs/roadmap.md#090) is what's next:** the sections of the releases that shipped leave it, and 0.9.0
  takes what 0.8.0's sign-in left: an external login linked to an account that exists, an abandoned registration
  removed, a guest beyond one browser, a founding that sees everything written, an invitation's email whatever becomes
  of its inviter; and a vendor polled into the inbox, an adapter whose actions act scaffolded.
- **The docs' example app in the scaffold's shape** (`dotnet levee new --composition`): Composition registers the
  operations, the unit of work, the jobs, the drains, the inboxes and the access policy, and holds the principals; the
  Host calls it, sets up sign-in and maps its surfaces. The pages that show them say where each goes
  ([Operations](docs/operations.md#you-write), [Security](docs/security.md#you-write), [Sign-in](docs/sign-in.md#an-external-provider)).
- **The brief, tightened:** the same shapes in fewer words, leaving room under its size for what's next.
- **Revoking, and what's immediate:** a member removed and a key revoked stop at once; a refresh token revoked ends its
  session or device at its next use; an access token is inactive at introspection at once and lives out its lifetime at the
  Host ([Sign-in](docs/sign-in.md#revoking-and-whats-immediate), [decision](docs/decisions/revoking-and-whats-immediate.md)).
- **[Roadmap](docs/roadmap.md#090):** 0.8.0's Identity adds a subject in many scopes, its membership read by row-level
  security and the dispatcher, and a guest who becomes a member, the web's tokens refreshed and revoked. 0.9.0, what
  every app still writes by hand: a declared quota, a recompute held to the inputs it read, a table only the platform
  reaches, an action with no idempotency key, a paid public read kept for everyone, a process that gives up recorded, a
  request host's observations drained, a member's unit in the catalog, every answer read only so far, and a
  tenant's endpoint: its origin a value on the connection, its credential held to it, no private destination, each send
  signed.

### Repository
- **The sample apps under `tests/Fixtures`:** the sample consumer (`tests/Fixtures/Sample`), the sample web and its
  contracts, and the identity stand-in move out from among the test suites; the brief, the guides and `AGENTS.md` point
  at their new place ([its decision](docs/decisions/sample-apps-under-tests-fixtures.md)).

## 0.7.1 (2026-12-05)

Levee's first stable release, on Oxbow 1.0.0. 0.7.0 was tagged but never published: a stable package can't depend on a
prerelease, and Levee depended on Oxbow's release candidate. 0.7.1 is 0.7.0 on Oxbow 1.0.0.

**Upgrading:**

- **Oxbow 1.0.0:** `Levee.Oxbow` and `Levee.Testing` depend on Oxbow 1.0.0, where they depended on 1.0.0-rc.1. An app that
  names Oxbow's packages itself moves them to 1.0.0.

### Repository
- **CI packs as a release does,** at a stable version, so a prerelease dependency fails a pull request (NU5104) rather
  than the release: 0.7.0 was tagged but never published for it.
