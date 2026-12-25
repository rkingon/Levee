# Changelog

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

## 0.24.0 (2026-12-25)

Signing in for B2B, and as your own people. `o.SignIn.InviteOnly()` makes an account only for the address a first sign-in
just proved where a pending invitation names it, so the wrong Google account picked from an invitation is told who it is
and makes nothing; the invitation's link tells the provider who's expected (`loginHint`, passed on as `login_hint`), and an
accept that names its invitation answers `invitation.another_address` to the wrong account rather than "no invitation".
`o.SignIn.ExternalLogins().NewWithoutAsking(GoogleDefaults.AuthenticationScheme)` skips "new here?" for an app where a person
can't have an account another way. Under `dotnet levee dev`, the Host's `Identity:Dev:People` declares who a team signs in
as, claims and all, each a single choice on the dev provider's page, their account made at their first sign-in. The read
design proposed for 0.24 moves to 0.25.

**Upgrading:**

- **Levee.Invitations' schema is at version 5:** run the 0.24 Tool's modules (`LeveeSchema.Modules(LeveeComposition.Modules)`)
  and grants, as every deploy does, before rolling 0.24 Hosts that compose invitations: a 0.24 Host refuses to start on an
  older one. A 0.23 Host runs beside it ([From 0.23 to 0.24](docs/deploying.md#from-023-to-024)).

### Levee
- **`IAcceptsInvitation`:** an accepting write (`Joins = Join.Invited`) names the invitation its link carried, and accepted by
  an account that doesn't hold the address it's pending to, it's refused `invitation.another_address`, the address masked in
  its message, rather than `scope.uninvited`: the page can say "you're signed in as another account". Nothing is accepted,
  linked or merged ([Invite-only](docs/sign-in.md#invite-only)).
- **`sign_in.uninvited`:** a first-party sign-in of an address no invitation names, under invite-only: no account was made
  ([errors](docs/reference/errors.md)).

### Levee.Identity.Host
- **`o.SignIn.InviteOnly()`:** a first sign-in makes an account only for the address it just proved (a code's, or the email
  an external login's provider vouches for) where a pending invitation names it. Anyone else is told who they proved they
  are and that no account was made, and nothing is: the external login's page offers "Use another account" and, to someone
  with an account, adding the login to it. An account that exists signs in as it did. Guests, a way to register with no
  address to prove, or no Levee.Invitations composed refuse the start beside it
  ([Invite-only](docs/sign-in.md#invite-only), [the decision](docs/decisions/invite-only-sign-in.md)).
- **`login_hint` reaches an external login's provider:** the authorization's hint, or the address a person typed, is sent
  on with Google's, Microsoft's and OpenID Connect's challenge, so the provider preselects the account; `ExternalLoginState.Another`
  asks it again with `prompt=select_account`.
- **`SignInMethods.NewWithoutAsking(scheme)`:** a scheme added at start whose login no account holds makes the account at
  its first sign-in, never asking "new here, or add to an account?"
  (`o.SignIn.ExternalLogins().NewWithoutAsking(GoogleDefaults.AuthenticationScheme)`), for an app where a person can't have
  an account by another way in; a name the sign-in page doesn't offer refuses the start
  ([Sign-in methods](docs/sign-in.md#sign-in-methods),
  [the decision](docs/decisions/a-start-schemes-first-sign-in-makes-the-account-without-asking.md)).
- **The dev sign-in page offers the people an app declares:** `Identity:Dev:People` in the Host's
  `appsettings.Development.json` lists who a team signs in as under `dotnet levee dev`, each an email or a subject, a name
  and claims, offered first on the dev provider's page as a single choice, their account made at their first sign-in without
  asking; `dotnet levee dev signin --as` naming one's email or subject signs in as that person, claims too. A person the
  page couldn't take, or a subject declared twice, refuses the start. The page fills its email with the authorization's
  hint ([sign in](docs/dev.md#sign-in),
  [the decision](docs/decisions/the-dev-sign-in-page-offers-the-people-an-app-declares.md)).

### Levee.Web
- **`/sign-in?loginHint=<address>`:** the web's sign-in tells the provider who's expected (an invitation's link), carried
  through its same-site step; only ever a prefill ([Webs](docs/web.md)).
- **`sign_in.uninvited`** from `SignInWithProofAsync` and `SignInWithCodeAsync` under the provider's invite-only.

### Docs
- **[Invite-only](docs/sign-in.md#invite-only)**, with the Examples' invitation email linking to the web's sign-in with its
  address as the hint and its accept naming the invitation.
- **The roadmap's read design moves to 0.25:** a read that records a write of its own and a read that waits for the write
  in flight stay open, proposed for 0.25.
