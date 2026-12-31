---
status: built
release: 0.33.1
from: a consumer
---

# A consent page that chooses nothing where an organization may be picked

Built: where the Host takes whole organizations (`t.ParentConnections()`), a member's consent page starts with nothing chosen.
It shows no words and no Allow until they pick a project, one of its sub-scopes or an organization; then it shows what the client gets
there, and Allow grants that. Connecting the same client again starts from what they last connected it to that's still
offered, an organization included, since they picked it themselves. No setting. Without `t.ParentConnections()` the first
partition is chosen, as before.

An app's own page may draw Allow with nothing chosen: its answer grants nothing and comes back with the choice it posted shown,
or as it was where it posted none, the consent still waiting. So a page written before this answers in two steps.

**Why:** the choice is between one project and every project, and the page made it: the first partition in the list, which for the
consumer was one where the client could do nothing, a press of Allow away. Where the member had no project, it chose the organization.

Not taken:
- **Choosing the organization:** the widest access offered is never the default.
- **A setting for it:** neither preselection is one an app should want back.
