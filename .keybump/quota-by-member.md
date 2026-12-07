---
bump: minor
---

## Upgrading
- **A quota counted by a member needs the schema of 0.10.0:** `migrationBuilder.UpgradeLeveeSchema()` as the owner, then
  Levee's grants; a Host declaring one doesn't start until its role may run `levee_quota_take_value`. A quota by subject
  or scope keeps every count it has.

## Levee
- **`[Quota(..., By = QuotaBy.Member, Member = nameof(Address))]`** counts each value of an input's member, whoever sends
  it (sign-ups per address): in the scope the operation runs in, or across the platform for one in none. A `string`,
  `Guid`, `int` or `long`, or a value object written as one, never nullable; counted as Levee writes it, so wire values
  that read alike count alike. Operations sharing the quota count a member of one type in one kind of place, or the Host
  doesn't start ([decision](docs/decisions/a-quota-counted-by-an-input-member.md)).

## Levee.EntityFrameworkCore
- **A member's count is kept under a keyed digest, never the value:** the Host sends the value's SHA-256, and
  `levee_quota_take_value` counts its HMAC by a secret made with Levee's schema (`levee_quota_secret`, the owner's alone),
  keyed with the quota's name and the scope, so every Host counts one value alike. A Host counting by a member starts
  only where its role may run the function.

## Docs
- [Operations](docs/operations.md#counted-by-a-member-of-the-input) shows a quota counted by a member: what's one value,
  where it's counted, what's kept, and what holds one limit across a deploy.
