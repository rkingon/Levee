---
bump: patch
---

## Levee.Web
- **`<HxLink>` keeps the reader's place in WebKit too:** the height held while a tab's regions fetch is the page's
  tallest measure, and where a browser clamped the window anyway, it's put back where the reader was once they're in.
