---
bump: patch
---

## Levee.Cli
- **`dotnet levee docs` opens a link to what has since moved** where the site sends it (a decision a release listed under
  Why not, a page renamed), keeping the fragment of a page moved whole, and a status's heading on the decisions page lists its
  decisions.
- **A page's link to the changelog names the release's tag** in the tool, as on the site, so an upgrade reads the notes of
  the version it's moving to rather than `main`'s.

## Docs
- **Two decisions of one title are each linked at their own anchor** on the site (the held one at `-1`, as the tool opens
  it): a link to the earlier, and the later's "supersedes", no longer land on the later.
