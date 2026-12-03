---
status: declined
release: 0.0.1-alpha.6.3
from: a consumer
---

# A web's route slug resolved to a scope, with retired slugs redirected

Declined: the web resolves `/{org}/{project}` to the operation's scope itself, through a read operation, and redirects a
retired slug as its own route.

**Why:** which slugs a product has, whether an organization or a project may rename one, how long a retired slug
redirects and who may reserve it are product choices. Nothing about them lets wrong code compile: the scope the web
names is still authorized by the access policy and held by row-level security, whatever the route said.
