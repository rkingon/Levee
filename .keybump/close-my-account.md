---
bump: minor
---

## Upgrading
- **Every validating Host, writer and queue worker runs this release before the app lets a person delete their account**, and
  Levee's schema is upgraded (`UpgradeLeveeSchema`), its modules installed (Levee.Identity's at version 5) and the runtime role's
  grants run again (`LeveeSchema.Grants`) first: the call is refused, nothing changed, where any is from before.
- **A membership is made at read committed alone**: every way one is made (a grant, an acceptance, a founding, the Tool's
  `LeveeOwner.GrantMembershipAsync` and `GrantParentMembershipAsync`) refuses another isolation level (SQLSTATE 25001). A Tool
  that imported members in a repeatable-read transaction opens a read-committed one.

## Levee
- **`ICallerAccount.EndAsync`: a person deletes their own account**, from their own write's handler, with or without their
  tenant's ending (`IMemberships.EndAsync`) beside it, in either order: every membership of theirs removed in the same
  transaction, `scope.last_owner` where that leaves another partition or organization with no holder of the top role (judged as
  the write commits, everything rolled back), `account.person_only` for anyone but the person with their own token (a
  delegate, staff, a guest, a key, a client, a job or process, a write sent from inside another, an assistant's call), and no
  write sent after it. Levee.Identity's; refused where a process doesn't activate its Host side
  ([An account ended by its person](docs/security.md#an-account-ended-by-its-person)).
- **`account.ended`**: a membership made for a subject whose account ended, whichever way in waited on the ending.

## Levee.EntityFrameworkCore
- **A subject's memberships ended, and none made again**: `levee_subject_end`, each partition's fence and mapping, each turn and
  the subject taken in one order, polled (`store.contention` past ten seconds); `levee_subject_ended` refuses every membership
  made after, by a trigger on both membership tables, so every way in (a Host of the release before included) holds to it; the
  top role judged at COMMIT, and the identity provider's ending of the account required beside it.

## Levee.Identity.Host
- **`ICallerAccount` answered**: the memberships, then the account's ending in the same transaction once the identity login's grants
  for its proof, finisher and sweep are checked; the finisher runs once the write commits, the sweep where it fails.

## Docs
- **[An account ended by its person](docs/security.md#an-account-ended-by-its-person)**: the shape, who may, the order its holds
  are taken in, and what to read first.
