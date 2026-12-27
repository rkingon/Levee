---
status: open
release: 0.26.0
from: a consumer
---

# A development certificate a phone or an emulator trusts

Open: `dotnet dev-certs` makes a self-signed leaf certificate, which Android won't install as a user CA, so neither a Custom
Tab nor a debug build trusts a Host served with it; the iOS simulator takes it as a root. Asked for: `dotnet levee dev`
offering a development CA (or `dotnet levee dev certs --mobile`, making one and serving its leaf) and saying how to trust it
on each platform.

**Why:** not built: Levee would make and keep a certificate authority on the developer's machine, and each platform's trust
(a simulator's keychain, an emulator's user store, a debug build's network security config, the browser behind a Custom Tab)
is the developer's own act, which a command can't do for them. Meanwhile the recipe is documented, and a device served
through a tunnel (`--public-url`) needs no certificate of the machine's at all ([A native app](../sign-in.md#a-native-app-in-development)).
