---
status: built
release: 0.12.2
from: a consumer
---

# A web's start refused for another web's image, in a test project that references both

Built: outside Development, a web starts held to the images its own assembly (the application's,
`IWebHostEnvironment.ApplicationName`) and its root component's (`MapLeveeWeb<App>`, which can live in another project)
show, with every Web project either references. The process's entry assembly counts only for an application named for
no assembly (renamed in its options), which is the process that runs it.
`TwoWebsTests` starts two webs in one process, each on its own images, and holds a referenced Web project's images
and a root component's from another project.

**Why:** the entry assembly is the web's own only when the web is the process. A test project that references two webs
is the entry assembly of both, and references each, so each web's start was held to the other's images, and refused.
