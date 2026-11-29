---
status: built
release: 0.0.1-alpha.4
from: the maintainer
---

# A contract diff

The baseline is a committed `catalog.json` beside the Host, written by `dotnet levee catalog --write` one way (ordered,
indented), and `dotnet levee diff` fails every change to it not recorded; a breaking change passes only by being
recorded, in the same change, with no flag. `check` holds every project that publishes one, and `new` publishes the
scaffold's catalog.

**Why:** A contract change that strands its clients is a shape every app ends up guarding by hand. The baseline lives
with the code, so the platform's published language is reviewed as a diff, not inferred from a git ref or a package.
`diff` judges an input and a result by their exchanges across the deploy: a caller's input (which may leave out a member
that has a default) and a job's, read strictly by the new platform; an answer read tolerantly by a client built on the
published catalog, and an answer the old platform kept (a key's replay, a process's step) read tolerantly by the new
one. Every classification is one question per exchange, whether the reader reads what the writer wrote, so a change
strands whoever can't: a new member without a default strands both sides, a result member no longer taking null strands
what was kept, and an internal operation or a subscription is judged only by the readers it has. Every unrecorded change
fails, not only a breaking one, as a public API change does: one left out would hide the next. `check` holds it because
it's the one gate an app runs, and a contract change is wrong code no rule sees from the code alone; the scaffold's
catalog is proved to be what its build serves, so an app is held from its first change.

The contract is written by the generator (`LeveeContractAttribute`), which alone sees a reference's nullability, and
LEVEE020 refuses it, and the generator's other assembly attributes, written by hand. What the platform kept is two
exchanges, a key's replay and a process's step, each by the rule it's kept by (`Declared`, compiled into the
dispatcher's descriptor and the diff), and whether a key keeps an answer is one rule with the catalog's `replayable`
(`SecretHolding`, compiled into the generator and the dispatcher), so losing `replayable` strands the kept answer a
key's retry reads. What the platform kept is judged as written by any release before, not just the published one, since
a key's answer or a step's outlives a release: a result member losing its default, or its default changing, strands it.
Whether a key keeps an answer at all is compared on both sides (`Declared.KeptByKey`), so a write become a read is a
break.
