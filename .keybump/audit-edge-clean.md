---
bump: major
---

## Upgrading
- **An in-process MCP server's `tools/list` asks `Principal` who's listing whenever it lists a tool of Levee's:** where neither the access policy
  nor an admission answers listing and no operation is listed to staff alone, it used to list every tool asking no one. A `Principal` that throws for a
  `tools/list` request (no tool's parameters) now fails the listing with `caller.unconfirmed`, as a call does; one that
  maps a presented credential or a signed-in user to no one lists none. There, a request that presented nothing and maps
  no one is still listed every tool; elsewhere it's listed none, as before.
- **The count of wrong tries is ended by each serving Host as it runs:** until every replica runs 0.20, a code-only
  sign-in or a first-party grant answered by a 0.19 replica ends the count before the app's checks, as 0.19 did. No
  schema change.

## Levee.Mcp
- **An in-process `tools/list` is held to the caller's credential's access words, as `GET /ops` is:** a key or token
  limited to some words was shown every tool where the policy lists no one by caller (each call outside its words still
  refused). It's the same listing `GET /ops` asks, `cacheScope: private`
  ([What a caller is shown](docs/security.md#what-a-caller-is-shown)).

## Levee.Identity.Host
- **A code-only sign-in and a first-party grant end the count of wrong tries only with the sign-in:** the count was
  ended before the account's last checks (lockout, `CanSignInAsync`, a guest's account) on the Code page, and before the
  app's sign-in decision at the first-party grant, so a right code for an account that couldn't sign in, or one the app
  refused, still cleared it. It's ended once nothing else refuses, by the account's id while it still holds the address
  confirmed, unlocked, its security stamp as read, so a wrong guess counted as the code is spent never refuses it, and
  whichever lookup found the account (one another sign-in confirmed the address for meanwhile) its count ends alike.

## Levee.Web
- **The ended-session guard lets through only the methods Levee maps at the sign-out path (`GET`, `POST`):** an app's own
  endpoint on another method there ran with a session that had ended, as no one.
- **A live page on the app's own sign-in page spelled in another case stays there:** its stream told to sign in again
  compared the page's path by case, so `/app/LOG-IN` went to `/app/log-in` again and lost where it goes back to; it's
  matched unescaped and whatever its case, as the server routes it.
