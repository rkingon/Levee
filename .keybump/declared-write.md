---
bump: patch
---

## Upgrading
- **An operation declaring `Effects.External` alone no longer changes the app's data through Levee's ports:** an
  endpoint's subscription, a plan, a flag or settings, an API key, a registered client, staff, an invitation, a
  membership, a partition claim, a consent, a signal, an inbound replay, or a job it enqueues, starts or inserts through
  Oxbow's client, each refused with its fix where it was allowed. Move the change to an operation that declares the write
  (`Effects.Write`, or `Effects.Write | Effects.External` where it also acts outside the platform). The webhook delivery
  operation stays `Effects.External` alone: what it changes goes to a write of its own ([deploying](docs/deploying.md#from-016-to-017)).

## Levee
- **`IConsents.RevokeAsync` needs the person's operation to declare `Effects.Write`.**

## Levee.EntityFrameworkCore
- **Memberships, a parent named by the platform, partition claims and signals hold the declared write:** an External-only
  operation's grant, revoke, founding, claim or signal is refused, as a read's was.

## Levee.Webhooks
- **An endpoint is changed and a delivery replayed only by a declared write;** the delivery operation still sends
  External-only.

## Levee.Plans
- **`IPlans`' writes need a platform operation declaring `Effects.Write`.**

## Levee.ApiAccess
- **Keys and registered clients are issued, handed over and revoked only by a declared write.**

## Levee.Identity
- **Staff are granted and revoked only by the platform's declared write.**

## Levee.Invitations
- **An invitation is made, revoked and declined only by a declared write,** at a partition, at a named parent, or by the
  person.

## Levee.Inbound
- **A delivery is replayed only by a declared write.**

## Levee.Oxbow
- **`IJobs.EnqueueAsync` and `IJobs.StartAsync` need the enqueuing operation to declare `Effects.Write`:** an External-only
  handler's enqueue is thrown with its fix after the caller's own refusals, as a cancel already was, and so is a job it
  inserts straight through Oxbow's client; a read's enqueue is answered `effects.undeclared` as before.
