---
status: held
release: 0.12.2
from: a consumer
---

# The client a person or a guest signed in through, on their record

Held: a person's or a guest's record is the subject and its session; the client is asked of the app's sign-in decision
(`SignInAttempt.Client`), which decides whether they sign in through it. Reopened once a second app needs the client in
its operations.

**Why:** one app has asked, to key settings of its own by client; what an operation does shouldn't depend on which of
the app's own clients sent it unless more than one app finds it does.
