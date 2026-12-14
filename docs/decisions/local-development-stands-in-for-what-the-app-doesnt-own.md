---
status: open
release: next
from: the maintainer
---

# Local development stands in for what the app doesn't own

Open, slotted into [0.16.0](../roadmap.md#0160): under `dotnet levee dev`, everything outside the app's own processes and its database is a stand-in by default, each with an opt-out to the real service, per provider or per scheme. A vendor's delivery is captured, not sent ([its inbox](../dev.md#inbox)); an identity provider is Levee's own dev provider, signing in as anyone through the app's real callback ([sign in](../dev.md#sign-in)); mail, SMS, push and webhooks are captured. Postgres is always real. Today a port's setting can choose a development adapter the app writes, and a Host has a Development sign-in of its own; this makes the stand-ins the default, rather than each app's work.

**Why:** a laptop running the app shouldn't need a vendor's secrets, a provider's registered redirect, or a fixed port, and shouldn't send a real customer a real email; and what Levee holds (row-level security, grants, transactions) lives in the database, which a mock would hide.
