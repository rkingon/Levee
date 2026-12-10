---
bump: patch
---

## Levee.Web
- **A refusal takes focus to its first refused field** from wherever else in the form it was, the submit button htmx gave
  it back to by its id included, as `generate form` writes one, and focus already on a refused field stays there, never
  taken by a `[data-focus]` heading the answer brought
  ([its decision](docs/decisions/a-generated-forms-refusal-takes-focus.md)).
