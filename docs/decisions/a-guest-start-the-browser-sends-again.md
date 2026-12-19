---
status: built
release: 0.19.0
from: a consumer
---

# A guest start the browser sends again itself, with the credential reserved for its guest

Built: a guest start from a browser holding a session that isn't live (it signed out, its session ended, a sign-in's answer
is on its way) reserves the credential its guest goes into, as since 0.15.0, and, answered through `LeveeResults.Failure` or
a fragment's failure, is a `307` to the address it posted to, `levee_reserved=1` added to its query, the reservation's cookie
with it and nothing in its body. A browser follows a 307 with the same method and body (a plain form, `fetch`, htmx's
`XMLHttpRequest`), so the form's token and key arrive again, and that try makes the guest in the reservation: one action. A
try carrying the marker is never sent round again (one that still presents no reservation is answered `guest.unavailable`),
nor is one sent before a sign-out that retired the reservation it carried; one sent again after someone signed in meanwhile
goes on only under a token naming them, so its visitor's form is refused; an app answering the failure itself answers it
as it did. A fragment's failure, which clears the response before answering, keeps the cookies the response already
carried, as an endpoint's failure does, but an antiforgery cookie minted for the form it was rendering (it would replace the
browser's own), and isn't stored. The marker is the query's, so a proxy in front of the web passes `levee_reserved`
through ([Every replica](../deploying.md#every-replica)).

**Why:** a consumer's funnel, its first answer a post fragment, answered `guest.unavailable` to every first answer after its
person was signed out by the sign-in's landing. The reservation is the browser's to present, and the fragment's failure
cleared the cookie that carried it, so every try reserved again and never had it. With the cookie kept, a no-script form
still showed the error once before its retry worked; the browser now does that retry. The protocol is the one 0.15.0 built:
the reservation is made by the form at the form's time and used by its next try, and nothing of it moved to the sign-out,
which an earlier attempt here showed can't be done without new ordering between a sign-out, its successors and the forms
that follow.

**Stated limit:** a sign-out that presents the session but not its reservation (sent before the browser held it), landing
between a guest's move into the reservation and its first write there, frees the session and leaves that guest signed in:
the browser's next request is that guest, and signing out again ends it. Ending it would need the sign-out to retire an
unused reservation it never saw, which would equally end a guest the browser started after the sign-out was sent.
