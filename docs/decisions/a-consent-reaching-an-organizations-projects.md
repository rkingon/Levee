---
status: built
release: 0.33.0
from: a consumer
---

# A member's consent offering the projects their organization's membership reaches, and what a narrower role leaves out

Built: the consent page a member connects a third-party client on offers the partitions they reach, read in their own
unscoped unit through Levee's function (`levee_membership_reach`): those they hold a membership of their own in, then those
under a parent they're a member of, once each, each with the sub-scopes the app offers. Their own are on every page, every
one, as 0.32 offered them; the rest 50 to a page, by parent and key, "Show more" continuing after the last; the client's
earlier connection, and the partition chosen, are offered on every page. For the partition chosen the page shows the words the member's roles there,
their own and the parent's together, grant of those asked (`MemberGrantsAsync`, as the dispatcher reckons them), and the
rest apart, left out. Allow grants exactly that: read again as it's posted, and where the partition chosen no longer grants
what the page showed, or the page didn't list it, or the form carries no page's seal, nothing is granted and the page comes
back as it is now (`ConsentState.Changed`). A partition granting none of what was asked is refused. The consent stores the
words granted, so a refresh never grows past them, and holds while the member reaches the partition by either membership,
as before. An app's own page gets the same (`Omitted`, each partition's `Chosen`, `Direct`, `Parent` and `Level`, `Choose`,
`More`); one written for 0.32 posts as it did, another radio than the chosen coming back to the page with that one chosen
and first. Each choice carries its kind (`ScopeLevel.Partition`), for a choice of another kind a later release offers.

**Why:** the consumer's members belong to the organization and to none of its projects, so the page, which offered only a
membership of their own, offered them nothing, and a client asking one word their role didn't grant was refused whole. The
organization's membership already reached its projects for every call (`context.ParentRole`); the page was the one place
that didn't list them.

How it holds:
- **Read as the member.** The function answers only in the member's own transaction at no partition and no parent (not the
  platform's, not a pinned parent level), only their own subject's rows, the parent named only where they're its member, and
  never more rows than asked. A choice is held on the answer by reading the member's roles there again, never by its having
  been listed.
- **Nothing granted unshown.** The answer is read against what its page showed, sealed to the consent and the client: the
  partition's words and the writes among them, and the partitions it listed. A request a 0.33 page showed is kept with a mark
  its form never posts back, so a 0.32 Host, answering it, finds the request posted isn't the one kept and grants nothing.
- **An installation from before.** Where the function is missing, or the runtime role can't run it (the grants not run since),
  the page offers the member's own partitions, as 0.32 did, and a warning names the migration and the grants, asked afresh
  each time, so an upgrade under a running Host is read from its next page.

Not taken:
- **A parent's own name beside the partitions it reaches**: they're marked "through an organization", never its key; an app's
  own page has the key (`Parent`). Where the Host takes whole organizations, the parent is offered by name as a choice of its
  own (`t.ParentNames`, [a member connecting a client once to a whole organization](an-organization-wide-connection.md)).
- **A filter by organization**: without its name, an organization could be labelled only by its key. Pages instead.
- **A connection acting across the organization's projects** from this choice: a delegate is bound to the one key chosen, as
  before. A grant at the parent is a kind of its own, with its own claim and checks:
  [a member connecting a client once to a whole organization](an-organization-wide-connection.md).
