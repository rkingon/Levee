---
status: built
release: 0.9.0
from: a trial
---

# Background polls in a test's Host take the answers other tests queued

A Host with a vendor's wire faked (`AddLeveeVendorWire`) schedules no poll and runs none already queued; a test polls a
connection when it means to, `wire.PollAsync(source, connection, ct)`, its page queued on the wire. A fixture that wants the
schedule says so as it composes, `PollsInBackground()`, in a fixture of its own.

**Why:** a fixture's Host is shared by every test of its collection, and a wire answers each send in turn, so a poll on its
own schedule takes whichever answer is next. Tying the hold to the wire a test already fakes leaves nothing to remember.
