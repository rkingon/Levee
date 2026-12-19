---
status: held
release: 0.8.0
from: the maintainer
---

# OAuth's authorization-code and refresh-token grants: a user's consent, and a connection's grant kept and refreshed

Superseded by [a user's consent exchanged, and its grant kept](a-users-consent-exchanged-and-its-grant-kept.md): built in 0.11.0 (`AddLeveeAuthorizationCode<TSettings>`), its consent begun and its callback checked by Levee since 0.17.0.

Held: Levee makes OAuth 2.0's [client-credentials grant](provider-client-credentials.md) alone. A vendor that acts for
each of the app's users, by their consent (an authorization code exchanged for a refresh token, refreshed on every node),
is the adapter's until then: its token sent per call as a [`ProviderCredential`](per-call-credentials.md), and the
grant kept where the app keeps it. A registration for it would be named for its grant (`AddLeveeAuthorizationCode`, say),
as client credentials' is for theirs. A first build of it, and three reviews of that build
([#63](https://github.com/rkingon/Levee/pull/63)), found what a grant kept between nodes must hold before it ships:

- **A consent's generation.** Every send, and both sends of a 401's retry, are bound to the consent they started under:
  a disconnect or a reconnect of the connection to another account holds on every node's next send, a send never joins
  a read made before such a change, and a retry whose consent changed under it is never sent to the new account.
- **A refresh in progress, fenced in the store.** Committed before the exchange, so no other node spends the same
  refresh token while it's under way, and the node that started it can keep what it got even after a failed write; and a
  write fenced by it, so a lease that ran out writes nothing.
- **Spent, never sent again.** An exchange that may have reached the vendor without an answer it could use (none at
  all, one cut off, a 200 whose body isn't a token) leaves the refresh token spent: sent again, it's a reuse a vendor may
  answer by revoking the grant (RFC 9700 §4.14.2), so the connection is consented again. Levee's retries stop at the
  wire for such an exchange, and no handler of the app's hands it to the wire twice, a primary handler's wrapper included.
- **A code consumed once.** A consent's authorization code recorded as spent before it's handed over, so a callback
  delivered twice exchanges it once, and its result fenced against a newer connect or disconnect.
- **A grant's scope.** A connection's grant is its operation's scope's, keyed by Levee, never by a string of the app's,
  and a platform operation, whose scope is every tenant's, holds none.
- **Encrypted at rest.** A refresh token is a standing credential to a user's account: kept encrypted before any store
  sees it, its key ring every node's and kept across deploys, which is the app's choice of where (its database, a vault,
  a cloud's key service) and which the registration would refuse to start without.
- **A durable store, fenced leases, the runtime role reading it only through Levee's writers,** and a conformance kit any
  store passes, Postgres's in CI.

**Why:** a grant kept between nodes is a state machine across two systems, the vendor's and the store's, and each
transition a review found missing (a reconnect, a lost answer, a lost write, a second callback) is a grant revoked or a
write sent to the wrong account. Client credentials have none of it, since another token is one exchange away, so they
shipped first and alone. Reopened by an app whose vendor acts for each of its users;
built in 0.11.0: [its decision](a-users-consent-exchanged-and-its-grant-kept.md).
