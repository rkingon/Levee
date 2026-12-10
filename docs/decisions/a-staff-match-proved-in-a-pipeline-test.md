---
status: held
release: 0.12.0
from: a consumer
---

# A `Levee.Testing` helper proving a staff grant matches someone at sign-in

Held: matching a person to a grant (`IStaff`, by an address they verified or its domain) is Levee.Identity's, as they
sign in, and Levee's own tests hold it. The app's part is its decision, told `attempt.Staff`: its pipeline test sends the
decision's operation with `Staff` true, and false, as Levee sends it (`levee.identity`), and asserts which web admits
staff.

**Why:** a helper that runs the match without a sign-in would prove Levee's matching from the app's tests, a second,
partial copy of what the provider does, while the decision it feeds is already the app's operation to test.
