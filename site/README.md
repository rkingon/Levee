# Levee documentation site

From the repository root, use Node.js 24 and npm.

```sh
cd site
npm ci
npm run dev
```

Open <http://localhost:4321/Levee/>. The rules index is at `/Levee/rules/` and each diagnostic has a stable URL such as `/Levee/rules/levee004/`.

`npm run build` builds the static site in `site/dist/`, with `/Levee/llms.txt` indexing every page for agents (`src/pages/llms.txt.ts`, in `src/lib/sidebar.mjs`'s order), then `scripts/check-llms.mjs` checks it links every page and rule. The pages themselves reach an agent as markdown through the tool, `dotnet levee docs`. Run `npm run preview` to serve that build locally, including its search index.

The landing page is `src/pages/index.astro`, its handler example `src/components/HomeHero.astro` (which reads the diagnostic from the analyzer), and its body the repository README's block between `<!-- front -->` and `<!-- end-front -->`, written relinked to `src/content/front.md` as the site syncs: edit the README, never that file. Everything else is the repository's markdown: `docs/sidebar.json` lists each page (`docs/<slug>.md` at `/<slug>/`) in its section, the rule pages are `docs/rules.md`'s sections with what the build says (`docs/reference/rule-messages.md`), and the decisions' index and "Why doesn't Levee…?" are generated from `docs/decisions/`. The Astro integration (`src/lib/sync.mjs`) regenerates the ignored `src/content/docs/` directory when dev or build starts, pulling each page's snippets from `docs/Examples` (`src/lib/snippets.mjs`); old URLs redirect as `sidebar.json` says. `npm run snippets` refreshes each page's copy of its snippets, and `npm test` checks them, the guide template, every link and every decision (`scripts/docs.test.mjs`). [docs/contributing.md](../docs/contributing.md) is the author's side of it.

The llms check also fails if text from a trial leaks into `llms.txt` or a page: the trials live in a private repository, read from `$LEVEE_TRIALS` (by default `~/levee-trials/repo/trials`), and the check is skipped, saying so, where there's none (CI).

`npm run build:versions` builds what's published, into the same `site/dist/`: every release from its own tag (`v*`, with that tag's site) at `/Levee/v/<version>/`, and the latest release, by SemVer, again at the root, so the pinned tool's links are its version's and links already out there read the latest release's. A release is a tag a Publish run succeeded on, read from GitHub's API: unauthenticated locally (the repository is public, so it's rate-limited, not refused), with the workflow's token in CI; if the API can't answer, the build fails rather than guess. A tag's site from before alpha.5 is patched for its base, its version and its links, as `scripts/releases.mjs` says; from alpha.5 a build reads `LEVEE_DOCS_BASE` and `LEVEE_DOCS_TAG`. It needs the tags (`git fetch --tags`). `npm test` runs the script's own tests.

Select **GitHub Actions** as the repository’s Pages source. The site workflow deploys from main, on a change to the site and after each release publishes, to <https://rkingon.github.io/Levee/>.
