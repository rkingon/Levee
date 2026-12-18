---
bump: patch
---

## Upgrading
- **The Tool's refusal of a schema 0.18.0's upgrade didn't reach is one line:** its Fix is in the error's message now,
  not its hint, so a Tool that lets the exception go shows it on its first line. The scaffold's Tool catches what Levee's
  grants raise, says it as one line and exits 1; an existing Tool can do the same around its grants' command
  (`catch (PostgresException refused) when (refused.SqlState == PostgresErrorCodes.RaiseException)`, writing
  `refused.MessageText` and any `refused.Hint`, then `Environment.ExitCode = 1`).

## Levee.EntityFrameworkCore
- **`LeveeSchema.Grants` raises its refusal of an un-upgraded schema with the Fix in the message**
  ([Postgres](docs/postgres.md#the-runtime-role)).

## Levee.AspNetCore
- **The start refusal's Fix writes `host.ApiKeys(asDefault: true)`** where API keys are the Host's default scheme, as
  the Host composed them.

## Levee.Identity.Host
- **A member's or staff member's consent answered under another request user says so:** where the consent's form doesn't
  verify and the request's user (`http.User`) isn't the account its sign-in cookie presented, the refusal's description
  names that mismatch, with its Fix, in place of "That consent isn't one waiting for your answer."
- **What a staff connection spends under holds its consent's authorization too:** an approval kept or given and a
  credential's receipt issued or redeemed refuse a connection whose authorization is revoked though its standing row is
  live, as a 0.18.0 Host's revocation leaves it.

## Levee.Cli
- **The scaffold's Tool fails a refused deploy with the refusal's one line and exit code 1**, not an unhandled exception.
