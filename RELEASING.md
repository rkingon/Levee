# Releasing

From alpha.2: the release gate is the red team's bar, what an agent following the scaffold and the `Fix:` messages
would write; an independent audit runs alongside as continuous hardening, each finding a regression test and a fix in
the next alpha rather than a hold. A finding that keeps recurring in one area is answered by narrowing the language
there, not by another check. An audit prompt is framed as a correctness review: framed as an attack, the auditor's
provider filter refuses it.

From alpha.3.1: a trial is the gate's measure, in two kinds. Before a tag, on the release branch packed into a local
feed with its docs at that commit; after the release, on NuGet and the deployed site, as a consumer finds it. A gap
only the second finds is the release's (a site not yet deployed), not Levee's. A fix release ships what a trial found in
what the last release built; new shapes wait for the next alpha.

## Cutting one

A release is a branch whose pull request into main is squashed as `Release <version>: <what it is>`; merging it publishes.
Until then, each change has left its notes in `.keybump/` (`dotnet keybump release --dry-run` prints the release they
make).

1. **Trial the branch** packed into a local feed (`dotnet pack Levee.slnx -c Release -p:Version=<version> -o <feed>`),
   with its docs at that commit. What it finds is fixed on the branch, with its notes. Each trial, this one and step 7's,
   runs with fresh `NUGET_PACKAGES`, `NUGET_HTTP_CACHE_PATH` and `DOTNET_CLI_HOME`: the SDK's tool-resolver cache, under
   `DOTNET_CLI_HOME`, keeps the path a tool's version was first restored to, which `dotnet tool restore` doesn't replace,
   so a published trial after this one at the same version would run the local build.
2. **Ship the public API:** move each package's `PublicAPI.Unshipped.txt` entries into its `PublicAPI.Shipped.txt`,
   leaving `#nullable enable` alone in Unshipped.
3. **Snapshot the release before it** into `tests/Levee.IntegrationTests/Upgrades/<previous>/`: `schema.sql` and
   `grants.sql`, as that tag's `dotnet levee db schema` and `db grants` print them, so a test can upgrade from it.
4. **Retire the roadmap's items:** each one built becomes a decision in `docs/decisions/`, `release: next`.
5. **Release the notes:** `dotnet keybump release <version> --summary-file <file>`, the file saying what the release is
   in a paragraph. It merges `.keybump/` into `CHANGELOG.md` and deletes them, writes **Upgrading:** where a change
   gave one, stamps each decision's `release: next` with the version, and moves releases past the newest two into
   `docs/changelog/`. Last, so nothing the steps before it found is left out.
6. **Merge.** Publish (KeyBump's actions, on every push to main) finds each release in `CHANGELOG.md` that has no tag,
   runs every suite, then, from the commit that released it, builds and pushes its packages to nuget.org by Trusted
   Publishing, which is bound to `publish.yml` and the `nuget` environment: rename neither. Only then does it tag
   `v<version>` and make its GitHub release, so a tag is never ahead of its packages; a failed run is resumed by the next
   push, or by re-running it. Nothing is tagged by hand. The site workflow then builds the tag's docs at `/v/<version>/`,
   and at the root when it's the latest.
7. **Trial the published release** from NuGet and the deployed site, in its own fresh caches (step 1). What only it
   finds is the next fix release's.

## The account, outside any release

The `Levee.` package prefix isn't reserved on nuget.org yet. Reserving it, so that no one else publishes under it, is a
request the nuget.org account's owner makes to nuget.org, not a step of any release.
