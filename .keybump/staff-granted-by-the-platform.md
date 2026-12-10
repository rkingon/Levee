---
bump: minor
---

## Levee
- **`o.Staff()` and `IStaff`:** the platform's staff, granted by address or email domain in the platform's write
  (`GrantAsync`, `GrantDomainAsync`), revoked (`RevokeAsync`) and listed (`ListAsync`), a list no read that reaches it,
  however many sends up, keeps (`[Cached]`), since a sign-in changes whom a grant matched outside any operation.

## Levee.EntityFrameworkCore
- **Staff kept in Levee's schema:** `levee_staff` and its links, reached through Levee's functions alone; a Host declaring
  staff starts only where `LeveeSchema.Upgrade` and the runtime role's grants have run.

## Levee.Identity
- **A person matched to the platform's staff grant as they sign in** (`SignInAttempt.Staff`), by a verified address or its
  domain; admitted as staff, their session is held to the grant, refused from the next call once it's revoked.

## Docs
- **[Sign-in](docs/sign-in.md#staff-granted-by-the-platform):** staff granted by the platform.
