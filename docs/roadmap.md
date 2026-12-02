# Roadmap

What's planned for the next releases; each item becomes a decision in `docs/decisions/` once it ships.

## 0.0.1-alpha.5

- **Product analytics, first-party:** built, [its decision](decisions/product-analytics-first-party.md).

## 0.0.1-alpha.5.1

Fixes from the alpha.5 published trial.

- **A billed send records itself:** built, [its decision](decisions/billed-provider-sends.md). A
  `[ProviderAction(..., Billed = true)]` send from an operation's handler commits its record before it leaves, in a
  transaction of its own under the operation's scope, and its outcome after; `IBilledSends` reads them back, and
  `SendIdHeader` sends the id to the vendor. One outside any handler is refused (a test of an adapter alone records it
  with `Levee.Testing`'s recorder), and a Host with a billed action doesn't start until the database has the record.
- **A record that outlives its operation's rollback, compiled:** docs, [its decision](decisions/vendor-call-record-as-internal-operation.md).
  An internal operation a Composition class sends as the system, the caller's subject in its input, with an example
  and a test in `docs/Examples`.
- **A link's route in the Host:** open, [its decision](decisions/link-route-in-the-host.md); the docs say the token
  is the caller's principal, in a Host too.
- **A send id made where it's sent:** open, [its decision](decisions/key-made-where-its-sent.md); the docs say the
  operation that decides to send makes it, and their own example does.
- **A stale refusal isn't logged as a failed query:** built.
- **The brief's unlisted needs are Levee's gaps, not features to leave out:** built.
- **Product events lead with what's already there:** built; staff left out by `WithoutSubjects(SubjectKind.Operator)`,
  and LEVEE119 refuses a subject's kind compared by its text.
- **An API reference:** built, generated from each package's public API and XML docs.
- **A read that makes a billed send stays a read:** built; its record is Levee's write, in its own transaction.
- **A keyed vendor action tested alone:** built, `AdapterOperation.Enter()` in `Levee.Testing`, which only a test may
  reference (LEVEE002).
- **Oxbow's schema and grants from a Tool:** built, `LeveeJobsSchema` (`Levee.Oxbow`), which `dotnet levee db` prints.
- **A child of a root that is its scope:** built, isolated on its key to the root, with no copy of the scope.
- **An owner's bootstrap write across scopes:** built, `LeveeOwner.AcrossScopesAsync`, a Tool's alone (LEVEE018).

## 0.0.1-alpha.6

- **The web:** built. A `Web` role a web is held to whatever it renders with, and `Levee.Web`, the stack it may opt into
  (Razor rendered on the server, typed htmx, custom elements, Tailwind, Vite, live pages pushed over the stream), with
  `dotnet levee dev` and the generators. [The web guide](web.md) has it; its decisions start at
  [a web is a driving adapter](decisions/a-web-is-a-driving-adapter.md) and
  [scripts are elements](decisions/web-scripts-are-elements.md).

## 0.0.1-alpha.7

### Web

- **A component's images are the component's.** An image beside a `.razor` component (`Features/Tickets/TicketCard.razor`,
  `empty-state.png`) is built by Vite like a script (hashed, compressed, a few widths in modern formats, in the manifest),
  and the component gains a typed member for it (`TicketCard.Images.EmptyState`, carrying its URL, variants and intrinsic
  size), so a renamed or deleted image fails the build wherever it's used. `<Picture>` renders it (`<picture>`, `srcset`,
  `sizes`, `width` and `height`, so nothing shifts as it loads); an `<img src>` naming a co-located file by hand is
  refused with a LEVEE id and its `Fix:`. A shared Web project's images reach every web, as its elements do.

### Housekeeping

- **Every open decision decided.** Each decision still `open` is slotted into a release, held or declined, with why.
- **The roadmap is what's next.** A shipped release's section leaves it; what shipped is in the changelog and the
  decisions.
- **The changelog by release.** `CHANGELOG.md` keeps the current release and the one before; earlier ones move to a
  file per release under `docs/changelog/`.
- **The repository's sample apps under `tests/Fixtures`.** `tests/Sample`, the sample web and the identity stand-in move
  out from among the test suites; the brief and the guides that point an agent at `tests/Sample` follow it.
