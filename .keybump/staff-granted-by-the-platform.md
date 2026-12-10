---
bump: minor
---

## Levee
- **`o.Staff()` and `IStaff`:** the platform's staff, granted by address or email domain in the platform's write
  (`GrantAsync`, `GrantDomainAsync`), revoked (`RevokeAsync`) and listed (`ListAsync`), a list no read that reaches it,
  however many sends up, keeps (`[Cached]`), since a sign-in changes whom a grant matched outside any operation. A
  `StaffGrant` is to one target: `Target` (`StaffTarget.Address` or `StaffTarget.Domain`) and `To`, never both.

## Levee.EntityFrameworkCore
- **Staff kept in Levee's schema:** `levee_staff` and its links, reached through Levee's functions alone; a Host declaring
  staff starts only where `LeveeSchema.Upgrade` and the runtime role's grants have run.

## Levee.Identity
- **A person matched to the platform's staff grant as they sign in** (`SignInAttempt.Staff`), by a verified address or its
  domain, a provider-vouched email's included; every grant a sign-in matches is recorded, so an address's grant made for
  someone already staff by a domain is theirs alone. Admitted as staff, their session is held to the grant, a refresh
  keeping it whatever grant matches since, and refused from the next call once it's revoked.

## Docs
- **[Sign-in](docs/sign-in.md#staff-granted-by-the-platform):** staff granted by the platform, an operation per target,
  each sent with its own body (`{"address": ...}`, `{"domain": ...}`); a provider-vouched email matches a staff grant as
  well as an invitation; a revoked grant refuses its session's next call once every Host that validates or introspects
  its tokens runs 0.12.0.
