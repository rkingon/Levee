---
status: built
release: 0.18.1
from: an audit
---

# Every decision of Levee's reads what its own schemes answered

Built: a Levee decision reads only evidence — the answer one of Levee's own schemes gave (Levee.Identity's token
validation and cookies, the session `Levee.Identity.Session` names, the external ticket, the end-session hint as the
provider accepted it, Development's sign-in, an API key), taken at its handler before the Host's authentication service,
claims transformation or decorators see it, claims and properties together, bound to the very result it became. An entry
point (`/ops`, `MapLeveeApi`, a stream, MCP and its resource gate) maps the credential its endpoint's authentication
actually used, read from what Levee observed of that request: the default authentication, or the evaluation of the
endpoint's own policy by ASP.NET Core's evaluator. A Host's consent reads the session the one scheme its route names
answered, whatever a group's or fallback policy merges beside it. The app's mapping is handed a view of the request
whose user is that credential's claims alone, and what it makes is held to that credential: its subject, and every limit
its kind carries (a client's scope and words, a delegate's client, a parent's, a staff delegate's connection).

What that means for a Host's own pipeline, which stays the app's code:

- **A transformation** still runs and shapes `http.User` for the app's own code; it changes no caller Levee maps, no
  delegate's words, no account a provider page, a consent, an external callback or a sign-out acts for.
- **A result Levee didn't see answered for the endpoint** — one the Host copies, clones, renames or builds, a user it
  sets in place of Levee's, another scheme's answer it puts in place of what the endpoint's authentication evaluated, a
  policy merging Levee's credential with another success, or one an evaluator other than ASP.NET's selects — is no one,
  answered 401, never the anonymous caller or the claims it carries. Another request's credential is never this one's: the
  request maps no one, or its own credential where its own call answered it. A Levee credential refused anywhere in the
  endpoint's authentication refuses, beside any success.
- **An authentication service or policy evaluator of the Host's own** is watched where it's registered before Levee's
  (an authentication service there, like the authentications and policy evaluations the Host's own code makes, is the
  app's code, assumed: it can choose among the genuine credentials Levee's schemes validated for the request, never make
  one); one registered after refuses the Host's start, since what decided a request's credential would then be unseen. Where
  Levee.Identity is composed, so does an antiforgery data provider, which would replace the binding of its forms.
- **The provider's pages** act for the cookie the browser presented, its ticket copied as its handler read it, whatever a
  validation event of the Host's makes of it, and their forms (a consent's answer too, and a Host's consent read by
  `Levee.Identity.Session`) are bound to that sign-in: one rendered for another sign-in is refused.

What stays the app's (its own schemes, the cookie's configuration, the passkey ceremony's state, the web process) is
stated in [Is the Host's own authentication pipeline something Levee defends against?](the-hosts-authentication-pipeline-is-trusted.md).

**Why:** 0.18.0 trusted the Host's pipeline because Levee's reads came after it; five reviews found a decision reading
a principal that pipeline had passed through, or pairing facts from two reads, and each fix patched one read. Reading
every decision from one kind of evidence, taken where Levee's own scheme answered, fixes the root once
([What Levee defends against](../security.md#what-levee-defends-against)).
