---
status: built
release: next
from: an audit
supersedes: the-hosts-authentication-pipeline-is-trusted
---

# Every decision of Levee's reads what its own schemes answered

Built: a Levee decision reads only evidence — the answer one of Levee's own schemes gave (Levee.Identity's token
validation and cookies, the session `Levee.Identity.Session` names, the external ticket, the end-session hint as the
provider accepted it, Development's sign-in, an API key), taken at its handler before the Host's authentication service,
claims transformation or decorators see it, claims and properties together, bound to the very result it became. An entry
point (`/ops`, `MapLeveeApi`, a stream, MCP and its resource gate, a Host's consent) maps the credential its endpoint's
authentication actually used, read from what Levee observed of that request: the default authentication, or the
evaluation of the endpoint's own policy by ASP.NET Core's evaluator. The app's mapping is handed a view of the request
whose user is that credential's claims alone, and what it makes is held to that credential: its subject, and every limit
its kind carries (a client's scope and words, a delegate's client, a parent's, a staff delegate's connection).

What that means for a Host's own pipeline, which stays the app's code:

- **A transformation** still runs and shapes `http.User` for the app's own code; it changes no caller Levee maps, no
  delegate's words, no account a provider page, a consent, an external callback or a sign-out acts for.
- **A result Levee didn't see answered** — one the Host copies, clones, renames or builds, a user it sets in place of
  Levee's, a policy merging Levee's credential with another success, or one an evaluator other than ASP.NET's selects —
  is no one, answered 401, never the anonymous caller or the claims it carries. A Levee credential refused anywhere in
  the endpoint's authentication refuses, beside any success.
- **An authentication service or policy evaluator of the Host's own** is watched where it's registered before Levee's;
  one registered after refuses the Host's start, since what decided a request's credential would then be unseen.
- **The provider's forms** (its pages, a consent's answer) are bound to the sign-in the browser's cookie presented: one
  rendered for another sign-in is refused.

Still the app's, and stated as such: a scheme of the app's own (its answers map as its claims, as they always have,
never as staff); what a hand-written mapping makes of an app scheme's principal; the passkey ceremony's state, which
Identity reads through the app's authentication service (W1 holds the account a ceremony acts for, not the ceremony);
and the web process, whose pipeline and its generated `ForwardCredentials` choose which of the browser's tokens a call
carries — the Host validates whatever is sent, but can't tell which browser a token belongs to.

**Why:** 0.18.0 trusted the Host's pipeline because Levee's reads came after it; five reviews found a decision reading
a principal that pipeline had passed through, or pairing facts from two reads, and each fix patched one read. Reading
every decision from one kind of evidence, taken where Levee's own scheme answered, fixes the root once
([What Levee defends against](../security.md#what-levee-defends-against)).
