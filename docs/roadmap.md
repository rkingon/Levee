# Roadmap

What's planned for the next releases; each item becomes a decision in `docs/decisions/` once it ships. A release's
section leaves once it ships: what shipped is in [the changelog](../CHANGELOG.md), its earlier releases in
[docs/changelog](https://github.com/rkingon/Levee/tree/main/docs/changelog), and the decisions.

## 0.13.0

What a person signs in as, beyond the code: the addresses sign-in verified, a persona a shared environment signs in as,
and what a member reads before they consent, each shaped for every app rather than the one that asked.

- **A caller's verified addresses read by kind, and who holds one found:** an operation reads its caller's email or phone,
  of a channel the app declares, and an internal read of the platform's finds who holds an address
  ([its decision](decisions/verified-addresses-read-by-kind.md)).
- **A person found or made by the Tool:** a call of `LeveeIdentitySetup`'s, the address kept in the form sign-in compares, so a seed's persona signs in by a code as anyone does
  ([its decision](decisions/a-person-made-by-the-tool.md)).
- **An access word described once:** one line where it's declared, read by consent, MCP and the docs; the consent page
  saying how the client became known, and that it's unverified ([its decision](decisions/an-access-word-described-once.md)).
- **A post parameter a fragment can't bind, refused as the web starts,** where it's skipped unset today
  ([its decision](decisions/an-unbindable-post-parameter-refused-at-start.md)).
- **A sign-in hinted by its client:** `login_hint` prefills the page, never more
  ([its decision](decisions/a-sign-in-hinted-by-its-client.md)).

### If there's room

Levee's, each with a way through meanwhile; otherwise the release after.

- **A feed's page says rows are still to come** ([its decision](decisions/a-feeds-page-says-rows-are-still-to-come.md))
  and **a feed read from now** ([its decision](decisions/a-feed-read-from-now.md)).
- **One fill per kept read,** a billed fill's shared across replicas ([its decision](decisions/one-fill-per-kept-read.md)).
- **A billed send from a long step** ([its decision](decisions/a-billed-send-from-a-long-step.md)).
- **A read on one snapshot,** and a live stream that outlasts a stale read ([its decision](decisions/a-read-on-one-snapshot.md)).
