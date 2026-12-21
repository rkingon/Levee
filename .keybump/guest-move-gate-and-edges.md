---
bump: patch
---

## Levee.Web
- **A web with no provider sign-in runs its page's steps as no one, a session past its access token, only while the
  provider leaves the refresh it was asked unanswered and a guest's move is still to be answered:** a session store that
  can't be asked, a refresh never sent, or another replica's refresh still to be published answers the page's posts and
  steps 503 as everywhere else ([Webs](docs/web.md#in-production)).
- **A sign-in's same-site step past its minute starts again as it began:** `/sign-in/continue` with an expired step sends
  the browser to the app's page that asked for the sign-in, a guest's start, or the sign-in back to its page, as a sign-in
  that didn't finish is tried again, not to the bare sign-in.
- **A boosted navigation to a page whose HTML opens with a comment is a whole document:** the runtime takes the app's
  sign-in page's naming from its head as from any page's, so leaving a step for it drops the step's naming.
