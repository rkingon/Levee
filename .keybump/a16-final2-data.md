---
bump: patch
---

## Levee.Cli
- **`dotnet levee dev` takes a launch profile's spelling of the environment over the one inherited:** where the two
  differ only in case, the settings file is read by the profile's, as the Host it starts reads it.

## Levee.Identity
- **The dev provider refuses at start an OpenID Connect scheme it couldn't answer:** one whose tokens for the client its
  challenge names fail its audience check, whose authorization request is sent by a form post rather than a redirect, or
  that requires pushed authorization. The refusal says which.
