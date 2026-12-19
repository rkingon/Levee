---
status: built
release: 0.16.0
from: a consumer
---

# A development stand-in that delivers sign-in codes under `dotnet levee dev`

Built, as a capture: since 0.16.0 `dotnet levee dev` captures the vendor's own send, declared a delivery with its capture
registered, where Development answers the provider itself, and the code is read in its inbox ([the inbox](../dev.md#inbox));
a provider dev sends for real sends the code ([In development](../sign-in.md#in-development)). Levee still sends no mail: a code's delivery is the app's own operation
(`o.SignIn.EmailCodes(code => ...)`), through its own mail port, so a Host run without dev binds that port to an adapter of
its own that shows the code (a console, a local mail catcher, a directory), chosen by its setting in
`appsettings.Development.json`, as [sign-in's development outbox](../sign-in.md#in-development) is
([Providers](../providers.md#you-write)). An invitation and a staff grant match the address the code verified, as they
would production's.

**Why:** the port, the vendor and what a message says are the app's, and Levee holds no mailer to stand in for; a stand-in
of Levee's would be a second delivery path beside the app's, one the app's own operation and its audit never see.
