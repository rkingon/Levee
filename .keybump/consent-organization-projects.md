---
bump: minor
---

## Upgrading
- **The release's migration, `migrationBuilder.UpgradeLeveeSchema()`, then the Tool's grants,** for a member's consent page to
  offer the partitions their organization's membership reaches. Until both have run, a Host taking third-party clients
  offers members their own partitions alone, as 0.32 did, and logs one warning naming the fix
  ([From 0.32 to 0.33](docs/deploying.md#from-032-to-033)).
- **A word a member's roles don't grant is left out of their consent, the rest granted,** where 0.32 refused the whole
  request (`access.beyond_issuer`); a partition granting none of the words asked is still refused.

## Levee.Identity.Host
- **A member's consent page offers the partitions they reach through an organization's membership** beside their own, each
  with the sub-scopes the app offers: their own all on every page, the rest 50 to a page, "Show more" continuing; the
  client's earlier connection is offered on every page. For the partition chosen it shows the words the client would be granted and, apart, those the member's roles
  there leave out. Allow grants exactly what the page showed, read again as it's posted: where that changed, nothing is
  granted and the page comes back as it is now
  ([guide](docs/sign-in.md#third-party-clients), [decision](docs/decisions/a-consent-reaching-an-organizations-projects.md)).
- **An app's own consent page gets the same:** `ConsentState.Omitted`, `Choose`, `More` and `Changed`, and each
  `ConsentPartition`'s `Chosen`, `Direct`, `Parent` and `Level`. One written for 0.32 renders and posts as it did.

## Levee.EntityFrameworkCore
- **`levee_membership_reach`**, the function a member's consent page reads their reach through, in their own transaction alone.

## Docs
- [Third-party clients](docs/sign-in.md#third-party-clients): the partitions an organization reaches, what's left out, and
  an app's own page; [From 0.32 to 0.33](docs/deploying.md#from-032-to-033).
