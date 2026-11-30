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

The web: one stack for every web an app serves (a marketing site, the app, an admin), each thin, each scaffolded whole.
The stack is offered, not imposed: the `Web` role holds a web thin whatever it renders with, and `Levee.Web`'s rules
hold only a project that references it.

- **A `Web` role.** A web is a process beside `Client`: it references Kernel, Contracts, Client and Web, sees no
  Application, Domain or Adapter, and does no I/O of its own (no `Levee.Http`, EF, Npgsql, `HttpClient`): it reaches
  the platform only through `Levee.Client`. LEVEE002 holds the references. An app has as many webs as it serves,
  sharing plumbing through a Web project of its own.
- **`Levee.Web`.** The plumbing every app's web rewrote: Razor components rendered on the server (Blazor's static
  rendering, never an interactive render mode), htmx with idiomorph, and Vite, served from the host's own origin in
  development and linked from Vite's manifest by `<ViteAssets>` in production. Fragments, htmx's headers and
  antiforgery, with htmx configured once: eval off, a 422 swapped into its form, history fetched from the server, settle
  delay 0, morph scoped to where it's used, attribute inheritance off. A morph keeps what the client owns
  (`data-client-owned`), one policy for every element.
- **Scripts are elements.** Light-DOM custom elements (`extends LeveeElement`), one per file named for its tag, loaded
  the first time a page shows the tag; each connection's listeners and timers end with it. An element enhances markup
  the server rendered and renders none of its own; what spans the page (toasts, focus after a swap) is an element in the
  layout too. Chosen over `data-behavior` and Stimulus by [the web strategies trial](decisions/web-scripts-are-elements.md).
- **Styles.** Tailwind v4 through Vite's plugin, scanning the web's `.razor` files, with a theme of roles over variables
  the server emits so one stylesheet serves every brand; scoped CSS (`.razor.css`) is refused, since Tailwind never
  sees it.
- **Live pages.** A page follows a subscription: one stream per page, which renders what changed on the server as the
  page's caller and pushes it, so the server stays the one source of what's shown; a region whose fragment the stream
  can't render as it is fetches itself again on a signal. Content that streams as it's made comes as HTML over
  server-sent events.
- **The web's rules.** Razor and C# in .NET (an interactive render mode, `.razor.css`, a tag with no element, an
  element no markup uses); TypeScript, CSS and the bundle in Levee's Vite plugin, shipped inside the NuGet package so
  nothing ships to npm (a module's top-level side effect, `customElements.define` by hand, shadow DOM, an element that
  renders or fetches, a global listener without the connection's signal, CSS imported from a script, a page's script
  over its budget). Each fails with a LEVEE id and its `Fix:`.
- **`dotnet watch` is the dev command.** In development the host runs the web's Vite and proxies it; `dotnet publish`
  builds the assets. No package manager command to remember; Node and pnpm (or corepack) are prerequisites, checked with a
  `Fix:`, and an app's webs are one pnpm workspace, installed once at its root. `dotnet levee dev` runs
  every Host and web of the app at once.
- **`dotnet levee generate web <Name>`,** and `new --web Site --web Admin`, which calls it: a web with `Levee.Web`, its
  Vite project, the app's shared Web project on the first, a page sending one operation through the typed client, a
  form answering a 422, an element, and a test rendering them, building clean. `--public` for a web with no sign-in.
- **`dotnet levee generate live <Page> --from <Subscription>`:** a live page over a subscription the app adds after
  its webs, whole and tested: the list, the stream pushing it, the page following it.
- **Product events' `ui` field:** the page's route template and the htmx trigger a request came from.

## 0.0.1-alpha.7

- **A component's images are the component's.** An image beside a `.razor` component (`Features/Tickets/TicketCard.razor`,
  `empty-state.png`) is built by Vite like a script (hashed, compressed, a few widths in modern formats, in the manifest),
  and the component gains a typed member for it (`TicketCard.Images.EmptyState`, carrying its URL, variants and intrinsic
  size), so a renamed or deleted image fails the build wherever it's used. `<Picture>` renders it (`<picture>`, `srcset`,
  `sizes`, `width` and `height`, so nothing shifts as it loads); an `<img src>` naming a co-located file by hand is
  refused with a LEVEE id and its `Fix:`. A shared Web project's images reach every web, as its elements do.
