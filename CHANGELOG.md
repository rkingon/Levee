# Changelog

## 0.24.2 (2026-12-26)

The dev sign-in page offers the app's accounts, and a tab keeps the reader's place. Under `dotnet levee dev`, the dev provider's page offers each account holding a login of the scheme, as the dev provider last answered for it (email, name, claims), beside the people the Host declares and those used lately, in one dropdown, so a restart forgets no one the database holds. `<HxLink Href="/orders?tab=billing">` in Levee.Web is a link to a page of the web's that renders it on the server again without scrolling to the top, and LEVEE035 tells a link writing `hx-swap` by hand to use it. Nothing to migrate.

### Levee.Identity.Host
- **The dev sign-in page offers the app's accounts, in one list:** under `dotnet levee dev`, the dev provider's page offers
  each account holding a login of the scheme, as the dev provider last answered for it (email, name, claims), beside the people
  the Host declares and those used lately, in one dropdown with one "Sign in", so a restart forgets no one the database
  holds. Who the provider answered as is kept with the login in Identity's own token table (`levee.dev:`); a login from
  before is offered by its subject alone. `dotnet levee dev signin --as` naming an account's subject or email signs in as that
  account ([sign in](docs/dev.md#sign-in), [the decision](docs/decisions/the-dev-sign-in-page-offers-the-apps-accounts.md)).

### Levee.Web
- **`<HxLink Href="/orders?tab=billing">`:** a link to a page of the web's that keeps the reader's place: a boosted
  navigation whose page the server renders whole, swapped in with the window left where it was, never scrolled to the
  top, though the page is shorter until its regions fetch; the last tab clicked is the one shown; without script, a plain
  link. `Href` is the page's path from the web's root, the mount added; anything else refuses
  to render ([Moving between pages](docs/web.md#moving-between-pages), [the decision](docs/decisions/a-link-that-keeps-the-readers-place.md)).

### Levee.Analyzers
- **LEVEE035 tells a link that writes `hx-swap` by hand to let `<HxLink>` write it**, and takes `<HxLink>` as a component
  that writes its own htmx.

## 0.24.1 (2026-12-25)

Staff under invite-only. 0.24.0's `o.SignIn.InviteOnly()` admitted a first sign-in by a pending invitation alone, so a new staff member was refused: a domain's grant admitted no one new, and an app signing in by Google alone left staff no way in. Where the app declares staff (`o.Staff()`), a live staff grant now admits a first sign-in of an address it would match, as an invitation does, read by sign-in's module at schema 4 and matched once the account exists. Under invite-only, an external login is judged by the answer its new account keeps. Run the 0.24.1 Tool's modules and grants before its Hosts ([From 0.24.0 to 0.24.1](docs/deploying.md#from-0240-to-0241)).

**Upgrading:**

- **Levee.Identity's schema is at version 4:** run the 0.24.1 Tool's modules (`LeveeSchema.Modules(LeveeComposition.Modules)`)
  and grants, as every deploy does, before rolling 0.24.1 Hosts that compose sign-in's module: a 0.24.1 Host refuses to start
  on an older one. A 0.24.0 Host runs beside it, and is the rollback; never run the 0.24.0 Tool after
  ([From 0.24.0 to 0.24.1](docs/deploying.md#from-0240-to-0241)).
- **Under `o.SignIn.InviteOnly()` with `o.Staff()`, a live staff grant admits a new account:** an app that meant invitations
  alone to make its staff's accounts revokes its domain grants and the address grants no one has taken, and invites them
  instead.

### Levee.Identity
- **`levee_staff_admits`:** whether a live grant would match an address (an address's no one has taken, or an email at a
  domain's), read by Levee's staff unit alone and matching no one; schema version 4.

### Levee.Identity.Host
- **Under invite-only, a staff grant admits a new account:** where the app declares staff, a first sign-in makes an account
  for the address it just proved where a live staff grant would match it, as a pending invitation does, by a code, the
  first-party grant or an external login; the grant is matched once the account exists, as anyone's is. A new staff member
  a domain grants, or an address's grant no one has taken, was refused in 0.24.0 ([Invite-only](docs/sign-in.md#invite-only),
  [the decision](docs/decisions/a-staff-grant-admits-under-invite-only.md)).
- **An external login is judged by the answer its new account keeps:** under invite-only, the address its provider vouches for
  is read from the answer kept with the login, so one too large to keep admits nothing, rather than an account whose
  invitation or grant would never match it.

### Docs
- **[Invite-only](docs/sign-in.md#invite-only)** and **[Staff granted by the platform](docs/sign-in.md#staff-granted-by-the-platform):**
  a staff grant admits a first sign-in, and what its first token is; **[A persona the Tool makes](docs/sign-in.md#a-persona-the-tool-makes):**
  a persona is reached by a code alone.
