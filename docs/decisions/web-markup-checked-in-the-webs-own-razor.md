---
status: built
release: 0.0.1-alpha.6
from: the maintainer
---

# A web's element tags checked across the app's shared Web project

Built: an element more than one web shows lives in the app's shared Web project (`src/<App>.Web/ui/src/elements`), and
LEVEE027 holds it across projects. A web's build asks each project it references whether it has Levee.Web (a target
answering its directory) and adds those projects' element files to the web's analyzers, so a tag in the web resolves
against its own elements and theirs. The shared project's build copies the markup of each project beside it with a Vite
project (`../*/ui/package.json`) into one file in its `obj` (`levee-webs.markup`), which its analyzers read, so an
element a web shows counts as used where it's defined, and one no web shows is refused there. The same list reaches Vite:
the web's build writes `ui/.levee/shared.json`, from which `levee()` loads the shared elements by tag (a virtual module
the loader imports), holds their scripts to its rules and lets the dev server serve them, and `ui/.levee/shared.css`, which
`theme.css` imports so Tailwind scans the shared project's markup and C# class lists.

Still not read: markup written in C# (a `RenderTreeBuilder`, a string). A misspelled tag there isn't caught by the build;
the loader still says so in the console.

**Why:** an analyzer sees one compilation's files, and a `.razor` file given to a project's analyzers is compiled by its
Razor generator too, so the webs' markup reaches the shared project as a copy under another name. The shared project
reads its neighbours rather than its consumers because a project can't see who references it; a web beside it that
doesn't reference it can only make an element look used that its own build then refuses to resolve. One list, written by
MSBuild from the web's references, is what the analyzers, Vite and Tailwind all read, so they can't disagree about which
projects are shared.
