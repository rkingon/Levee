# Roadmap

What's planned for the next releases; each item becomes a decision in `docs/decisions/` once it ships. A release's
section leaves once it ships: what shipped is in [the changelog](../CHANGELOG.md), its earlier releases in
[docs/changelog](https://github.com/rkingon/Levee/tree/main/docs/changelog), and the decisions.

## 0.18.1

The next patch, already under way:

- **Staff through any MCP client:** the platform's staff connecting a client of their own, as a member does, which 0.18.0
  refuses at start; it continues on `staff-connector/0.18.1`
  ([the decision](decisions/staff-through-any-mcp-client.md)).
- **The Host's authentication pipeline, read past:** the session a consent's route reads, the provider key an external
  sign-in's callback reads, the `id_token_hint` a sign-out reads and the cookie's account with its freshness, each read
  from evidence taken before the Host's claims transformation
  ([the decision](decisions/the-hosts-authentication-pipeline-is-trusted.md)).
