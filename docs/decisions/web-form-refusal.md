---
status: built
release: 0.0.1-alpha.6
from: the maintainer
---

# A post fragment that sets `Http.Response.StatusCode = 422` by hand

Built: `Http.Refuse(error)` answers the post 422 and returns a `FormRefusal`, the form's to render again: each error by
the field it names (`Refused.For("text")`, matched whatever its case) and `Message` of the whole. Only a validation
failure refuses a form; any other fails the render as `.OrFail()` does. The web's own check is
`Http.Refuse("text", "Write something first.")`, the same refusal.

**Why:** every post fragment wrote the same `Refuse` method of its own (an error string, the status set by hand), and
kept only the error's message, so a platform's refusal of one field among several showed beside whichever field the
fragment guessed. One method keeps the status, the fields and the split between a refusal and a failure the same in
every web.
