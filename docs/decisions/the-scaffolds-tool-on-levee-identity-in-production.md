---
status: built
release: next
from: a trial
---

# What a production Tool does that the scaffold's leaves to `dotnet levee dev`, once the app moves to Levee.Identity

Built as documentation: [sign-in's steps from the scaffold](../sign-in.md#from-the-scaffold) say the scaffold's Tool
migrates the app alone and that a production deploy's Tool also makes the roles, the queue's tables and the runtime roles'
grants, as [the Tool, whole](../postgres.md#the-tool-whole) does, in the owner's order. No scaffold change.

**Why:** in development `dev` makes the roles and grants the app's, so a Tool built from the step alone worked there and
would deploy a production database its Hosts can't start on.
