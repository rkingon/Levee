---
status: open
release: next
from: the maintainer
---

# What a change does to the architecture, shown before its files

Open, slotted into [0.16.0](../roadmap.md#0160): `dotnet levee diagram diff <BASE.json> <HEAD.json>` compares two
[architecture models](a-diagram-of-the-app-read-from-its-build.md) and writes what changed as markdown for a pull
request's comment: operations and subscriptions, tables and their isolation, ports and adapters, vendors and what each uses
in development, projects and their references, modules, clients, sign-in methods; only the facts that changed. `dotnet
levee diagram --diff <ref>` builds the Host as it was at the ref, in a checkout of its own that's removed after, and
compares it with the working tree. What a model doesn't know stays unknown, with its reason, and two unknowns are no
change; a known fact is compared by its value alone. [The shape of an app](../shape.md#in-a-pull-request) has a GitHub
Actions job that posts it and replaces it on each push. It informs a review and gates nothing: `dotnet levee diff` is the
catalog's gate.

**Why:** an agent's change can add an operation a guest may call, a table no policy holds, or a vendor development reaches
for real, in files a reviewer may not open. Read from both builds, the structural change is the first thing they see, and
a fact the build can't prove is said to be unknown rather than passed over.
