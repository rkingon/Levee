---
bump: patch
---

## Levee.Web
- **A web with no provider sign-in admits its page's steps only while a guest's move holds the refresh:** past the access
  token, the refresh asked of the provider and left unanswered, the browser holding a guest's move still to be answered.
  A session store that can't be asked, or another replica's refresh still to be published, answers the page's posts and
  steps 503 as everywhere else ([Webs](docs/web.md#in-production)).
- **A sign-in's same-site step past its minute starts the sign-in again back to its page:** `/sign-in/continue` with an
  expired step sends the browser to where the web signs in with `?returnUrl=` the page the challenge was for, not the bare
  sign-in.
- **A boosted navigation to a page whose HTML opens with a comment is a whole document:** the runtime takes the app's
  sign-in page's naming from its head as from any page's, so leaving a step for it drops the step's naming.
