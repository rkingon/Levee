---
bump: patch
---

## Levee.Web
- **A sign-in that didn't finish is tried again from the page the app began it on**, the page that asked or the page whose
  form posted it, so a person passes through what the app asks there (a consent, a draft) again, where the page's link
  started a bare sign-in ([the decision](docs/decisions/a-sign-in-tried-again-from-where-the-app-began-it.md)).
