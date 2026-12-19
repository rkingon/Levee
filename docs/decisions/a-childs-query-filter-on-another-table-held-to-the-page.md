---
status: held
release: 0.12.1
from: an audit
---

# A child's query filter reading another table, held until its page commits

Held: as a page is kept, the root's and the child's rows are held and the child's query judged again, so a change to
either waits or is what it reads. A query filter reading another table (a related row's retirement) sees that table as it
is then, and nothing holds it: a change to it committed after the query was judged doesn't stop the page from being kept
([per child](../inbound.md#per-child)).

**Why:** the rows a filter reads are the app's model's, unknown to Levee until it reads the query; holding them means
reading a query's dependencies out of whatever the model's filters join, for a race the page's own rows already bound to
one page.
