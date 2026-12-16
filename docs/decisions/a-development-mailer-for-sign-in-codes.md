---
status: held
release: 0.13.1
from: a consumer
---

# A development stand-in that delivers sign-in codes under `dotnet levee dev`

Held: Levee sends no mail. A code's delivery is the app's own operation (`o.SignIn.EmailCodes(code => ...)`), through its
own mail port, so in development the app binds that port to an adapter of its own that shows the code (a console, a local
mail catcher, a directory), chosen by its setting in `appsettings.Development.json`, as
[sign-in's development outbox](../sign-in.md#in-development) is ([Providers](../providers.md#you-write)). An
invitation and a staff grant match the address that adapter's code verified, as they would production's. Since 0.16.0,
`dotnet levee dev` captures the vendor's own send, declared a delivery, and the code is read in its inbox
([the inbox](../dev.md#inbox)): an adapter of the app's own is for a Host run without dev.

**Why:** the port, the vendor and what a message says are the app's, and Levee holds no mailer to stand in for; a stand-in
of Levee's would be a second delivery path beside the app's, one the app's own operation and its audit never see.
