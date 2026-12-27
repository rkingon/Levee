---
status: built
release: 0.25.0
from: a consumer
---

# What a caller may do here, and listings showing only what it can use

Built: `context.Access`, the access words the caller may use in the operation's scope, as its unit of work found them
opening. A member's are what their roles there grant together (the declared roles' words, and their tenant roles' still
assignable, of those some operation declares), held to what their credential was issued (a delegate's consent, a job's
enqueuer's); any other caller's are its credential's words; null where nothing limits the caller. The app answers it from a
read of its own in the place (`access.mine`), and its pages hide the buttons it doesn't hold. A listing at a place hides what
the caller's roles there don't grant: a member its credential binds to a partition (a delegate, so MCP's `tools/list`) is
listed at that partition, and a member names one on `GET /ops` (`?scope=<scope key>`, `?parent=<parent>`). There, an operation
a membership decides (its input names the place, or it runs in the caller's own scope that is the place) is hidden unless a
role grants its word; a joining write, an operation of every scope's or the platform's, and one of the other level stay
listed by the policy, and the admissions read at the same place, in the same unit of work as the pin.

**Why:** the B2B app asking for tenant-defined roles also asked "what can this person do here?", so pages can hide buttons and
API and MCP listings show only what a person can use. Every such app writes it, and written by hand it drifts: a page reading
the role names and mapping them to words of its own disagrees with the database the first time a tenant edits a role, and a
cached answer hands one person's buttons to the next. Levee already resolves the words in the pin every call takes (W2), and
holds what a caller hands out to them (`access.beyond_issuer`); exposing that one set on the context, beside `context.Roles`,
means the page, the ceiling and the decision can't disagree. It's the context's, not a port's: it's a property of the call
already pinned, read without a second look, and it covers a credential that's no member as well. A read that reads it isn't
kept, nor any read it's part of, since what the build can't see (a helper, a call sent, a result written lazily) would
otherwise put it in a shared answer; LEVEE041 refuses it in a shared read's handler at build. A listing needs a place to
judge roles at, and has no input: the caller's own place where its credential names one, or one a member names on the
request, on the app's own path. Only a member names one, since the pin holds that it's theirs; an admission reading at a place
the policy never granted a key would answer something about that place by what it hides.

**Not:**
- **A grant.** `context.Access` and a listing only tell; each call is still `AuthorizeAsync`'s and its admissions'. A word the
  policy refuses the caller is in `Access` where their roles grant it: the policy is the app's.
- **A place on MCP's `tools/list`.** The protocol has no parameters for it; a delegate is listed at its partition, and anyone
  else at their own place or none, as before.
- **A union across a person's places.** "Here" is one place; a switcher asks each.
- **A place named by a credential's caller.** A key, a client or a caller held to a parent is listed at its own place alone.
- **On a subscription's context.** It holds no transaction and no pin; a stream that hides by access asks a read.
