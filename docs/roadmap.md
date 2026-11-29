# Roadmap

What's planned for the next releases; each item becomes a decision in `docs/decisions/` once it ships.

## 0.0.1-alpha.5

- **Product analytics, first-party.** Everything the app does as events, with nothing instrumented by hand: one per
  dispatched call (reads and a subscription's open and close included) with its operation, scope, subject, outcome and
  trace id, its input and result redacted by `[Secret]` and `[Personal]`, and one per HTTP request by its route
  template, never the raw path. A write's events go out through the outbox, never for a rollback; a read's are buffered
  and drained in batches; where they go is a drain, a hook like a log drain, with S3 a package of its own and nothing in
  Levee depending on AWS. Settles [an operation's result in
  `IOperationOutcome`](decisions/operation-result-in-outcomes.md).

## 0.0.1-alpha.6

- **A `Web` role.** A server-rendered web is a role beside `Client`: it references Kernel, Contracts, Client and Web,
  sees no Application, and reaches the platform only through the typed client, never an `HttpClient` aimed at `/ops`;
  LEVEE002 holds the boundary. An app has as many webs as it serves, sharing plumbing through a Web project.
- **`Levee.Web`.** The plumbing every app's web rewrote: Razor components rendered on the server, htmx and Vite, served
  from the host's own origin in development (`dotnet watch` is the one command) and linked from Vite's manifest by
  `<ViteAssets>` in production. Fragments, htmx's headers and antiforgery, with htmx configured once: eval off, a 422
  swapped into its form, history fetched from the server, idiomorph for swaps.
- **Styles and scripts.** Tailwind v4 through Vite's plugin, scanning the web's `.razor` files, with a theme of roles
  over variables the server emits so one stylesheet serves every brand; scoped CSS (`.razor.css`) is refused, since
  Tailwind never sees it. Scripts are behaviors an element names (`data-behavior`), loaded only by a page that has one
  and returning their own cleanup; a behavior enhances a native element, so a form still submits without scripts.
- **Live pages.** A page follows a subscription by signals: one stream per page, each `IChangeSignals` signal an event
  that elements re-fetch on, so the server stays the one source of what's shown. Content that streams as it's made
  comes as HTML fragments over server-sent events.
- **The web's rules.** Checked by `Levee.Web`'s build in .NET, so nothing ships to npm: CSS imported from a script, a
  script bundle over its budget, and a `data-behavior` naming no behavior (or a behavior no page names) fail with a
  LEVEE id and its `Fix:`. htmx's eval is set by `<ViteAssets>` rather than checked.
- **`dotnet levee new --web`.** An app is backend only unless it asks: `--web Site --web Admin` scaffolds each web with
  `Levee.Web`, its Vite project, a page sending one operation through the typed client, and a behavior, building
  clean.
