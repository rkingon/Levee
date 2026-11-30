---
status: built
release: 0.0.1-alpha.6
from: the maintainer
---

# An event a response raises named by a string on each side, its detail untyped in the browser

Built: an event a response raises is an `HxEvent<TDetail>`, declared once as a static field of the web or its shared Web
project and raised with `Http.Response.Trigger(NoteEvents.Saved, new NoteSaved(...))`; the build writes each one into
`ui/.levee/events.d.ts`, augmenting `HTMLElementEventMap` and `DocumentEventMap`, so an element's
`this.on(document, 'note-saved', e => e.detail.text)` is checked against the server's record. A detail is a record of
what TypeScript reads as `System.Text.Json` sends it (text, numbers, booleans, `Guid`s and dates as text, lists, records
of the same, any nullable); anything else is refused by LEVEE035 rather than written as `unknown`. A live page's stream
events are `SseEvent`s the same way, and `LiveEvent` and `LeveeLive` take one, never a string.

**Why:** `HxTrigger("notes.changed", new { ... })` on the server and `addEventListener('notes.changed', ...)` in an element
are two strings and two shapes no build compares, which is what LEVEE035 ended for htmx's attributes. Refused, not
`unknown`: an `unknown` detail type-checks every listener as a cast would, so the declaration would type nothing it
couldn't read, and an enum or a dictionary is a shape the server sends differently than it reads (an enum's number, a
dictionary's keys as they're cased). A detail is a record because htmx hands an element any other value wrapped as
`{ value }`, and takes a member named `target` for itself. A generator writes no file, so it writes the declaration file
inside a comment of the source it adds, and Levee.Web's build copies it out of `obj` (the web's
`EmitCompilerGeneratedFiles`); a shared Web project's events reach the web through its assembly metadata, since a
referenced assembly's initializers aren't there to read.
