---
status: built
release: 0.18.0
from: a trial
---

# A module's Host side activated by composing it

Built ([A module of Levee's own](../modules.md#a-module-of-levees-own)): a Host is generated `AddLeveeHost` and
`MapLeveeHost` from the Host sides it references, which activate and map each with the Host's own choices (`o.Identity(...)`,
`o.ApiKeys()`, `o.Webhook<TSource>(pattern[, root])`, each source it serves). Only a Host gets them: a worker sharing the
Composition references no Host side and acquires no route or credential; a Tool referencing Identity's Host side for its
owner verbs serves nothing; a Host that signs people in alone maps sign-in without `/ops`. A Host's own call of a side's
`Add…` or `Map…` beside them fails the build with where its choices go (LEVEE196).

What a module's sender may do is the module's to declare and Levee's to hold: an invitation's or a webhook's sender is
granted the delivery operations the app configured for it (by their types, never a word they share), refused everything
else whatever the policy grants by kind, and the app's policy keeps its veto (`_ when request.ModuleGranted => null`). A
drain's grants follow the drains the app declares: each names its login (`d.Login`), the Tool calls the same registration
(`LeveeOwnerPlan.Of(services)`) and grants those roles (`LeveeSchema.Drains`), and takes back from a role no drain names any longer what a
drain's grants gave it, a database an earlier release granted read for its drains the first time. A login left in the
settings grants nothing.

**Why:** a trial wrote eleven references across five projects to compose its modules, and each Host side's activation and
mapping by hand; most of it was what the scaffold now generates. Activation stays per Host, by what that Host references,
so a process decides what it serves by what it references; and the grants a sender or a drain gets follow what the app
declared, never a name a principal or a setting happens to carry.
