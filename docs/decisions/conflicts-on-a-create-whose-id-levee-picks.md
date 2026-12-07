---
status: built
release: 0.9.0
from: a trial
---

# `Conflicts` on a create whose id Levee picks

Built, at run time: as an operation declared `Idempotency.Conflicts` commits, a row it inserted keyed by an id its own call
made (`context.NewId()`), with nothing it inserted carrying a unique key that would refuse a repeat, fails the operation
`internal`, saying the three ways out: the id from the input, a unique natural key in the model (`HasIndex(...).IsUnique()`),
or `Idempotent`. A key counts only unfiltered, whole, and over no column holding a made id; rows are judged by key as stored,
across every save of the call, a later delete or change included. LEVEE105's fix stays as it was.

**Why:** A trial's agent declared every create `Conflicts`, though `context.NewId()` picked each id, so a repeat made a second
row. The build can't tell who picks an id; the call can. LEVEE127 has every operation sent in a test, so the refusal is met
in the suite whenever a test reaches the create, rather than first in production; it can't prove a test reaches that branch.
