---
status: built
release: next
from: a trial
supersedes: a-new-fragment-routed-without-a-restart
---

# A new fragment answering as soon as it hot-reloads

Built: a web maps its `[Fragment]` components as it starts and again on each hot reload, the same way, so one
`dotnet watch` adds, or a route or parameter it changes, answers without a restart
([The dev loop](../web.md#the-dev-loop)). A change the start would refuse (a route routing can't parse, or a
constraint it can't make, among them; judged before anything is published) maps nothing of it and is logged with its
`Fix:`; the last mapping that held stays in service until a save fixes it. What routing finds only as it matches (a
regex constraint's pattern, compiled when first used) isn't judged here.

**Why:** under `dotnet levee dev` a restart is the whole of `dev` (its watches run without Ctrl+R), so a new fragment's
post answered 404 beside the page that hot-reloaded with it. The objection held before, a second way of mapping that only
development runs, doesn't apply: it's the start's one mapping run again, with the start's checks, and only what triggers
it is development's.
