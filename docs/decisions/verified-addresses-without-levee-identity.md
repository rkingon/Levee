---
status: built
release: 0.12.0
from: a trial
---

# An invitation accepted without Levee.Identity, its verified addresses written by hand

Built: an app signing people in with another provider registers `AddLeveeVerifiedAddresses<YourPerson>(p => [p.VerifiedEmail])`,
read from the caller as the Host made it from the provider's token (the email only where the token says it's verified),
never from the request; `IVerifiedAddresses` is asked with the caller (`request.Principal`). A pipeline test of an
acceptance gives each person theirs with Levee.Testing's `AddLeveeVerifiedAddressBook()`, `book.Verify(subject, address)`.

**Why:** every agent of wave 0's trial wrote its own `IVerifiedAddresses`, reading `email` and `email_verified` from
the current HTTP request, since [the guide](../security.md#an-invitation-by-address) said only to register the
provider's own; a send through the dispatcher has no request, so two of them couldn't test an acceptance through the
pipeline at all. What the provider verified is part of who the caller is, so it rides on the record the Host makes, which
every way in (a request, a test's send, a job restored by `IJobPrincipals`) carries.
