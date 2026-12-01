---
status: built
release: 0.0.1-alpha.6.1
from: a consumer
---

# A vendor that takes a form-encoded body (an OAuth token endpoint)

Built: `ProviderRequest.PostForm(path, record)` sends one of the vendor's records as `application/x-www-form-urlencoded`,
each member a field named as the provider's wire names it, written as one value, a null one left out. LEVEE023 holds a
form's record as it holds any body, and each member to one value (text, a number, a boolean, an enum, a `Guid` or a
date): one predicate, `VendorBodies.FormValue`, compiled into the analyzer and the client's check before a send. A
token endpoint is an origin of its own, so it's a typed client of its own, with every vendor call's timeouts, retries,
failures, logs and billed record; its exchange is `Acts.Reads`, since another send issues another token and changes
nothing else. A form's secret is a body, never logged, traced or recorded, as an `Authorization` header isn't.

**Why:** an OAuth client-credentials exchange is a form by RFC 6749, and every app with a vendor that authenticates by
one ends up making it. Without the shape it was a raw `HttpClient` behind LEVEE023's suppressions, with none of what a
typed client holds. A form is a flat list of fields, so a member that's a list, a record or a converter's output has no
field to be and is refused rather than guessed at (a vendor's own nesting convention, `a[b]=c`, is no standard);
a vendor that takes a nested body takes JSON.
