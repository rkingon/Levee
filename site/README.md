# Levee documentation site

From the repository root, use Node.js 24 and npm.

```sh
cd site
npm ci
npm run dev
```

Open <http://localhost:4321/Levee/>. The rules index is at `/Levee/rules/` and each diagnostic has a stable URL such as `/Levee/rules/levee004/`.

`npm run build` builds the static site in `site/dist/`, with `/Levee/llms.txt`, `llms-full.txt` and `llms-small.txt` for agents (`src/pages/llms*.txt.ts`, in `src/lib/sidebar.mjs`'s order), then `scripts/check-llms.mjs` checks they hold every page and rule as plain markdown. Run `npm run preview` to serve that build locally, including its search index.

Edit the landing page in `src/pages/index.astro` and its handler example in `src/components/HomeHero.astro`. The example reads the diagnostic from the analyzer. The Astro integration generates the overview from the repository README, the documentation pages from `docs/*.md`, and the rules index and individual pages from `docs/rules.md`. It regenerates the ignored `src/content/docs/` directory when dev or build starts.

`npm run build:versions` builds what's published, into the same `site/dist/`: every release from its own tag (`v*`, with that tag's site) at `/Levee/v/<version>/`, and the latest release, by SemVer, again at the root, so the pinned tool's links are its version's and links already out there read the latest release's. A release is a tag a Publish run succeeded on, read from GitHub's API: unauthenticated locally (the repository is public, so it's rate-limited, not refused), with the workflow's token in CI; if the API can't answer, the build fails rather than guess. A tag's site from before alpha.5 is patched for its base, its version and its links, as `scripts/releases.mjs` says; from alpha.5 a build reads `LEVEE_DOCS_BASE` and `LEVEE_DOCS_TAG`. It needs the tags (`git fetch --tags`). `npm test` runs the script's own tests.

Select **GitHub Actions** as the repository’s Pages source. The site workflow deploys from main, on a change to the site and after each release publishes, to <https://rkingon.github.io/Levee/>.
