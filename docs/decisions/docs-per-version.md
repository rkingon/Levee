---
status: built
release: 0.0.1-alpha.5
from: a trial
---

# Docs per version (`/v/<version>/`)

The deploy builds every release from its own tag, with that tag's own site, at `/v/<version>/`, and the latest by SemVer
again at the root. What a build links is named once, from the version it's given, in `Directory.Build.props`
(`LeveeDocs`), and carried in the assemblies, so the brief's pages and `llms-full.txt`, the scaffold's `AGENTS.md`, each
rule's help link and the packed README are the pinned version's own.

**Why:** A trial's agent read alpha.3's site against alpha.3.1's packages: the site built from main, and nothing the
tool linked named a version. A release is a tag whose Publish run succeeded on its commit, read from GitHub rather than
from nuget.org, which lists a version only once it's indexed, minutes after the push that triggers the deploy; a tag
whose Publish failed or hasn't finished gets no tree, so it never takes the root to advertise an install NuGet can't
serve. The root is the latest release, so a link already out there (an older scaffold's `AGENTS.md`, an older rule's
help link) reads what's on NuGet rather than main, which can be ahead of it; a docs fix on main reaches the root with
the next release. A test holds the brief's URLs to the routes and headings the site serves, whatever version it's built
at.

A pre-release pack (`<version>.dev.<stamp>`) links the release it's packed for, a 404 until that's tagged, since the
root would silently be the release before's, which is how the trial went wrong; the local default (`0.0.1-dev`) is no
release and links the root. Each tag's build is told its tag, since a commit two tags share describes as either. A tag's
site from before alpha.5 named its base as a constant, described its own version, said it built from main and left its
links to the site at the root, so the build replaces exactly those lines and links and fails if one is gone, and no tree
may link outside itself, in its pages or its llms files; alpha.1 had no site, and alpha.2 and alpha.3 had no llms files.
A release's tree goes up once Publish has pushed its packages, run from main, which the Pages environment deploys from.
