---
bump: minor
---

## Upgrading

- **Resumable subscriptions are opt-in and use the Host's shared key ring:** an `IResumableSubscriptionHandler`'s positions
  are sealed under Data Protection; a Host with none logs a warning with its `Fix:` and reads those streams whole, as
  every other subscription is read as it opens. A Host whose ring is its own reads a reader resuming from another replica
  whole too, and logs a warning with its `Fix:` the first time it's sent a position sealed under a key its ring doesn't hold. For a live page to resume, upgrade every Web replica before the Hosts
  serve a resumable subscription to it: a 0.17 Web replica sends a feed's opening items again on a reconnect, as it
  always has.

## Levee
- **A subscription can resume where its reader was:** a handler that's an `IResumableSubscriptionHandler<TSubscription,
  TItem>` yields what is, read in one read-only operation with its feed's position, then `Resumable.At(position)`, then
  each change and the position past it; `ResumeAsync` answers the changes past a position, or null where its feed no
  longer keeps it, and a replay that finds a gap yields `Resumable.Reset`. Positions are sealed for the reader and bound
  to the stream's caller, scope, the caller's roles there and its input, for `LeveeOptions.SubscriptionResume` (an
  hour); a resumable stream whose caller now reads as another role ends with `stream.view_changed`
  ([Resuming a stream](docs/subscriptions.md#resuming-a-stream)).

## Levee.AspNetCore
- **A resumable subscription's stream resumes from `Last-Event-ID`:** it answers `Levee-Resumes: 1`, sends each position
  as a `position` event whose id the reader sends back, and says first `resumed` or `reset` (a position that's another
  stream's, tampered with, expired, or no longer kept), on any replica sharing the key ring.

## Levee.Client
- **`LeveeClient.ResumeAsync(subscription, after, ct)`** reads a stream in order as `ResumableEvent`s: `Reset` (every
  fresh open) or `Resumed`, its items, and each `Position` to resume from.

## Levee.Web
- **A live page's resumable stream resumes on reconnect:** each run up to a position is one `levee/run` event the browser
  takes whole; reopened, a feed adds only what came since rather than its opening items again, and a reset loads a feed's
  page again ([Live pages](docs/web.md#live-pages)).

## Levee.Analyzers
- **An `IResumableSubscriptionHandler` is a subscription's handler:** registered as one, and counted by LEVEE101 and
  LEVEE102 as a subscription's handler is.
