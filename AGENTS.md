# Working on Levee

Read [docs/principles.md](docs/principles.md) first: what belongs here and what doesn't. [README.md](README.md) has the stance
and the packages; [docs/contributing.md](docs/contributing.md) has how a page is written, its code compiled and the reference
generated.

- Hold the shape every app converges on: what every product ends up writing gets one conventional shape here, so agents
  in every repo write it the same way.
- An app owns every URL and every page its people see. Levee's defaults are plain and overridable; no Levee-branded
  route: every path Levee maps is one the app can move where it composes that part. Every person-facing page is fully
  the app's, rendered in its layout; Levee owns only redirect-style steps with no UI. All of it works under a path base.
  Levee.Web's pages hold it (`o.Pages`), and Levee.Identity's too, named where the Host composes sign-in, Levee's plain
  page where it names none
  ([docs/decisions/sign-in-pages-are-the-apps-components.md](docs/decisions/sign-in-pages-are-the-apps-components.md)).
- A rule belongs here only if leaving it out lets wrong code compile. A legitimate per-app choice goes behind a hook
  (`IAccessPolicy`, `IAdmission`).
- A rule's message is the instructions: what's wrong, then `Fix:` and the conventional shape. Its section in
  `docs/rules.md` has why, the wrong shape and the right one. `MessageTests` holds both.
- A consumer's request ends up in `docs/decisions/`, a file per decision, built, held, declined or open, with its reason;
  `release: next` until the release that ships it stamps it.
- Every rule has a test that proves it fires and one that proves it doesn't: `tests/Levee.Analyzers.Tests` for the build,
  `tests/Levee.IntegrationTests` for the database (run as the least-privilege role, never the owner).
- `tests/Fixtures/Sample` is a consumer in six roles; it must keep building with no suppressions.
- All packages ship in lockstep at the version their tag names. Every change adds its notes as `.keybump/<slug>.md`
  (`dotnet keybump add`), never an edit to `CHANGELOG.md`; a push without one is refused once a clone runs
  `git config core.hooksPath .githooks`.
- Internal by default: public is only what an app writes against. Levee's packages share the rest through
  `InternalsVisibleTo`; what generated code must reach stays public, and a rule refuses it written by hand (LEVEE020).
- Public API is tracked (`PublicAPI.Unshipped.txt` per package): a change to it is a deliberate diff, and a release moves
  Unshipped into Shipped.
- A module's reach into the rest of Levee's internals is tracked too (`InternalsReached.txt` per module and Host side),
  generated from its source: `LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests` rewrites it.
- Comments say why, never what.
