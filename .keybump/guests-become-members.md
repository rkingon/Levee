---
bump: minor
---

## Levee
- **`[SignedIn(Caller.Guest)]` and `IGuestPrincipal`:** a guest the provider started, `(string Subject, string ScopeKey)`,
  its scope its own subject; the dispatcher holds a guest and its jobs and processes to that partition whatever the policy
  grants (`scope.guest`), and `JobPrincipal.Guest` says a job was a guest's ([guests](docs/sign-in.md#guests)).

## Levee.Identity
- **A guest who becomes a member:** `o.SignIn.Guests(promotion => new <YourKeepGuestWork>(promotion.Partition, promotion.Member))`;
  a web's guest is started with no page, and verifying promotes it in place or merges it into the account it signs into,
  the app's internal operation sent once in the guest's partition before the member's cookie is issued, resumed by the
  sweep after a stop; a few guests an hour per client address, an unused one removed after `GuestLifetime`
  ([decided](docs/decisions/a-guest-who-becomes-a-member.md)).

## Levee.Analyzers
- **[LEVEE044](docs/rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes)** holds a
  guest's record to its shape, an `IGuestPrincipal`, and the generated mapping honors a guest's token only for its own scope.
