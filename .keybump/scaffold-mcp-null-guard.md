---
bump: patch
---

## Docs
- **[Sign-in, from the scaffold](docs/sign-in.md#from-the-scaffold), the Host:** its MCP takes `request.User is { } user ? LeveeSignIn.Principal(user) : null`, where the step's unguarded call didn't compile on a nullable user.
