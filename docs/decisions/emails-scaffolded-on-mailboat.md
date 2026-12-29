---
status: built
release: 0.31.0
from: the maintainer
---

# Emails as Razor components, scaffolded on Mailboat

Built: `dotnet levee generate emails`, and `new --emails` through it, writes the app a project of email templates on
[Mailboat](https://github.com/rkingon/mailboat), its renderer registered by the Adapter project and a snapshot test, with
Mailboat's packages and tool pinned ([An email's templates](../providers.md#an-emails-templates)). The app references
Mailboat itself and owns every file. No package of Levee's references it, and there's no `Levee.Mailboat`.

**Why:** every app that signs people in or invites them writes an email, and each was left to find its own way to HTML
that mail clients show. The shape around it is Levee's to settle (which role the templates have, where the renderer is
registered, which test project holds them), so it's written once here. A package isn't: Mailboat takes no part in an
operation's transaction or pipeline, as Oxbow does through `Levee.Oxbow`, so a wrapper would hold nothing and tie every
app's emails to Levee's releases. Its version is the app's to move, the one `generate emails` pins being the one its
snapshots were accepted at.

The mail port and vendor stay the app's (`generate adapter`). Reopened if Levee comes to render an email itself.
