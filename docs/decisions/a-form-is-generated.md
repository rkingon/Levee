---
status: built
release: 0.0.1-alpha.6
from: a trial
---

# A form, the most hand-assembled piece of a web

Built: `dotnet levee generate form <Name> --operation <Op> [--on <Page>]` writes a form sending one operation: a post
fragment and its `HxForm`, a field per member the reader types, the 422 with each error beside its field and what was
typed kept, focus on the first, a typed success event and a toast, the form placed on a page, and a test of the send, a
refusal and the keys the platform refuses a member by.

**Why:** a trial assembled each form by hand from seven pieces (the form, the post fragment, the operation's field keys,
the refusal's markup, the focus attributes, the success event, its listener), each a place to differ from the next form
and from every other app's.

**A field is named by its member's key.** The platform names what it refuses by the operation's members, as its handler
writes them (`text`) or as the path of an input it couldn't read (`$.text`), so the field carries that key and
`FormRefusal.For` matches both: a refusal always lands beside the field it's about. One naming no field the form shows
is said above it.

**Each field is read as text first.** A typed parameter that doesn't read is answered as a failure rather than the form,
losing what was typed; read as text and then as its member's type, a field that doesn't read is refused beside it, the
form kept as it was sent, before anything is sent.

**The form's own id.** A `Guid Id` is rendered with the form, fresh each time it's shown fresh and kept across a 422, so
a form sent twice is the operation's own conflict rather than a second write.

**What a form can't be is refused.** The operation's scope is the page's route, never a field; a member no reader types
(a list, a record, another `Guid`) is `--set`, a default, or a form written by hand; an operation held to a version is a
row's action, since a blank form has no version its reader saw.
