# Webs

## Levee decides

A web is thin: a process that renders pages on the server and reaches the platform only through `Levee.Client`, as the
browser's caller, owning no data, no handler and no vendor of its own. Every web an app serves (a marketing site, the
app, an admin) gets the same stack: Razor components rendered statically, htmx with idiomorph, Vite and Tailwind over a
theme the server emits, and scripts as light-DOM elements, so the server stays the one source of what a page shows and
every agent writes a page the same way.

## You write

A project of the `Web` role that references `Levee.Web` (`dotnet levee generate web` writes one, building clean):

```xml
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <LeveeRole>Web</LeveeRole>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../Acme.Notes.Contracts/Acme.Notes.Contracts.csproj" />
    <PackageReference Include="Levee.Client" />
    <PackageReference Include="Levee.Web" />
  </ItemGroup>
</Project>
```

Its composition: the web's plumbing, the platform's typed client with the browser's credentials forwarded, and the
pages mapped after the app's own sign-in. The client is typed by `LeveeWebCatalog.Catalog` (`using Levee.Generated;`),
generated in the web over every Contracts project it references ([A module's operations](#a-modules-operations)):

<!-- snippet: web-compose -->
```csharp
// Pages rendered on the server, htmx's antiforgery and fragments, and the web's Vite: run by dotnet watch, built by dotnet publish,
// served ahead of the app's routes and sign-in. Every page its sign-in and a consent answer with is the web's own component,
// in its own layout; it answers at /sign-in, /sign-out, /sign-in/continue, /guest and /live/recheck unless o.Paths moves one.
builder.Services.AddLeveeWeb(o =>
{
    o.Pages.SignOut<SignOut>();
    o.Pages.SignInFailed<SignInFailed>();
    o.Pages.SessionUnavailable<SessionUnavailable>();
    o.Pages.DevelopmentSignIn<DevelopmentSignIn>();
    o.Pages.ConsentRefused<ConsentRefused>();
});
```
<!-- end-snippet -->

<!-- snippet: web-client -->
```csharp
// The platform is reached only through its typed client, and the signed-in user's token goes with each call.
builder.Services.AddLeveeClient(LeveeWebCatalog.Catalog, http => http.BaseAddress = new Uri(builder.Configuration["Levee:Platform"]!))
    .AddHttpMessageHandler<ForwardAccessToken>();
builder.Services.AddTransient<ForwardAccessToken>().AddHttpContextAccessor();
```
<!-- end-snippet -->

<!-- snippet: web-map -->
```csharp
app.UseAuthentication();
app.UseAuthorization();
app.MapLeveeSignIn(); // a post to /sign-out: the session's tokens revoked, then the provider's session ended
app.MapNotes();
app.MapDriveConsent();
app.MapAgentDriveConsent();
// The pages and fragments, antiforgery on every request but a GET; what the pages link is served ahead of all of it.
app.MapLeveeWeb<App>();
```
<!-- end-snippet -->

The layout, the root component every page renders inside:

<!-- snippet: web-layout -->
```razor
@* The document every page renders inside: the routed ones (App), and each page Levee's sign-in answers with. *@
<!DOCTYPE html>
<html lang="en">
<head>
    <meta charset="utf-8" />
    <meta name="viewport" content="width=device-width, initial-scale=1" />
    <title>Notes</title>
    @* The web's own address, its mount included: every relative link and form on the page (settings, try) is beneath it. *@
    <base href="@($"{Http?.Request.PathBase}/")" />
    @* The brand's roles before the stylesheet that reads them, so the first paint has both. *@
    <ThemeVariables Theme="Brand.Theme" />
    <ViteAssets />
</head>
<body class="bg-background font-sans text-foreground">
    <SiteHeader Plain="Plain" />
    @ChildContent
    @* What spans the page is an element in the layout: a response's toast, a failure, focus after a swap. *@
    <levee-toasts>
        <ol data-toasts aria-live="polite" class="fixed bottom-4 right-4 flex flex-col gap-2"></ol>
        <template><li data-toast role="status" class="rounded-card bg-card p-4 text-card-foreground shadow-card"><span data-slot="message"></span> <button type="button" data-dismiss>Dismiss</button></li></template>
    </levee-toasts>
    <levee-failure>
        <div data-failure hidden role="alert" class="fixed top-4 right-4 rounded-card bg-destructive p-4 text-destructive-foreground"><p data-slot="message">Something went wrong. Try again.</p><small data-slot="trace"></small> <button type="button" data-dismiss>Dismiss</button></div>
    </levee-failure>
    <levee-focus></levee-focus>
</body>
</html>

@code {
    [Parameter] public RenderFragment? ChildContent { get; set; }

    [CascadingParameter] private HttpContext? Http { get; set; }

    /// <summary>A page of links alone (Levee's sign-in pages): the browser's antiforgery cookie isn't its to replace, so no form.</summary>
    [Parameter] public bool Plain { get; set; }
}
```
<!-- end-snippet -->

A page, its route a template the app's events group by:

<!-- snippet: web-page -->
```razor
@page "/{tenant}/notes"

<main class="mx-auto flex max-w-2xl flex-col gap-4 p-4">
    <h1 class="font-heading text-2xl font-semibold">Notes</h1>
    <NoteForm Tenant="@Tenant" />
    <x-saved class="text-sm text-muted-foreground"><output></output></x-saved>
    @* One stream per page. The list is the first paint, rendered with the page, and the stream pushes it again each time notes change. *@
    <HxLive Stream="@($"/{Tenant}/notes/live")">
        <HxRegion Get="@NoteList.For(Tenant)" Push="@NoteEvents.Changed" Rendered="true" />
    </HxLive>
</main>

@code {
    [Parameter] public string Tenant { get; set; } = "";
}
```
<!-- end-snippet -->

What changes after the first paint is a fragment: a component marked `[Fragment]` at a route of its own, which
`MapLeveeWeb` maps, loading what it shows through the `LeveeClient`, as the page's caller, before it renders. The build
writes its URL, `NoteList.For(tenant)`, typed as the parameters its route names, which the page's `<HxRegion>` takes:

<!-- snippet: web-fragment -->
```razor
@attribute [Fragment("/{tenant}/notes/list")]
@inherits Fragment<IReadOnlyList<NoteView>>
@inject LeveeClient Platform

<ul class="flex flex-col gap-2">
    @foreach (var note in Data)
    {
        @* Its id is the note's, which a push's morph matches the row by. *@
        <li id="@($"note-{note.Id}")" class="rounded-card bg-card p-4 text-card-foreground shadow-card">
            <p>@note.Text</p>
            <NoteTime At="@note.CreatedAt" />
        </li>
    }
</ul>

@code {
    [Parameter, EditorRequired] public string Tenant { get; set; } = "";

    // Sent as the page's caller before the list renders: the markup reads Data, loaded; a failure is answered as the browser should see it.
    protected override Task<Result<IReadOnlyList<NoteView>>> LoadAsync(CancellationToken ct) =>
        Platform.SendAsync(new ListNotes(Tenant), ct);
}
```
<!-- end-snippet -->

What a page shows, the platform answered: the web holds no state of the app's, and whatever it renders, the operation
authorized, scoped and audited.

**Held:** a web references Kernel, Contracts, Client and other webs alone
([LEVEE002](rules.md#levee002-a-role-references-only-what-it-may)), the packages serving pages takes
([LEVEE008](rules.md#levee008-the-core-and-a-web-reference-only-the-packages-they-may)), and does no I/O of its own but
the key ring ([LEVEE012](rules.md#levee012-the-core-and-a-web-do-no-io-of-their-own)); its client sends every Contracts
catalog it references ([LEVEE188](rules.md#levee188-a-webs-client-sends-every-contracts-catalog-it-references)); it
renders statically ([LEVEE025](rules.md#levee025-a-web-renders-on-the-server-statically)) and shows an image through its
member ([LEVEE042](rules.md#levee042-a-components-image-is-shown-through-its-member)). **You decide:** the pages and
the layout, the platform's address (`Levee:Platform`), and the handler that forwards the browser's credentials.

## The stack, and why

- **Razor components, rendered on the server, statically.** One page model, server-side state the platform already
  holds, and no circuit or WebAssembly: an interactive render mode is a socket per tab and a second way to do everything
  ([LEVEE025](rules.md#levee025-a-web-renders-on-the-server-statically)).
- **htmx, with idiomorph,** for what changes after the first paint, wired by Levee.Web's components to the typed URL of
  a fragment, so what's fetched, where it goes and how it's swapped are never strings
  ([Fragments](#fragments)); the server answers HTML. A morph keeps what the browser holds (focus, a caret, what the
  client owns) where a swap would replace it.
- **Vite,** run by the host in development and built by `dotnet publish`: modules reloaded as they're edited, and hashed
  files linked from its manifest in production. Nothing ships to npm: the package's runtime and Vite plugin are copied
  into the web's `ui/.levee` by its build.
- **Tailwind v4, over a theme of roles.** One stylesheet serves every brand; the markup says what a thing is
  (`bg-primary`), never what it looks like ([Styles and the theme](#styles-and-the-theme)).
- **Scripts as elements,** light-DOM custom elements loaded by tag, chosen over attribute-named behaviors and Stimulus by
  [the web strategies trial](decisions/web-scripts-are-elements.md).

Node.js 20.19 or 22.12 and later is a prerequisite of a web, and so is pnpm (or corepack, which ships with Node.js and
provides the pnpm the app pins), checked as it starts and as it's published, each with its `Fix:`.

## Fragments

A fragment is a Razor component marked `@attribute [Fragment("/{tenant}/notes/list")]`. `MapLeveeWeb` maps each one in
the web and in the shared Web projects it references, and renders it alone, whole before it's sent, as
`LeveeResults.Fragment<T>()` does. Its route's values bind to the `[Parameter]`s of the same names, read back as their
types (text, a number, a `Guid`, a date, a value object that parses: `IParsable<T>`); a value that doesn't read is a 404.
A post (`Method = FragmentMethod.Post`) binds its other `[Parameter]`s, its own and its bases', to its form's fields by
name, a repeated field to a `T[]`, `IReadOnlyList<T>`, `IReadOnlyCollection<T>` or `IEnumerable<T>`. A nullable value
type's field (`int?`, `DateOnly?`) sent empty is null, and a field not sent leaves its parameter as it was
([the decision](decisions/a-post-fragments-nullable-field.md)). A post's parameter no field binds (child content, a
dictionary, a `List<T>`) would never be set, so the build refuses it
([LEVEE158](rules.md#levee158-a-post-fragments-parameters-are-its-forms-fields)), and so does the web's start
([the decision](decisions/an-unbindable-post-parameter-refused-at-start.md)). The build writes the URL of each as a static `For` on
the component, its arguments the route's values: `NoteList.For(string tenant)`, `SaveNote.For(string tenant)`.

A fragment loads what it shows before it renders: it derives `Fragment<TData>` (`@inherits
Fragment<IReadOnlyList<NoteView>>`), whose `LoadAsync` sends through the `LeveeClient` as the page's caller, its route's
values and a post's fields already set, and its markup reads `Data`, typed, loaded and never null. Static rendering
doesn't wait for an `OnInitializedAsync` before it renders: a component that awaits there renders once before the await
ends, so markup reading what it loads reads it unloaded, a 500 against a real platform that a test whose stub answers at
once never sees. `Fragment<TData>` renders only once the load has ended, and the build refuses the other shape
([LEVEE036](rules.md#levee036-a-component-loads-what-it-shows-before-it-renders)).

- **A failed load** ends the render, answered as `LeveeResults.Failure(error)` would be: the problem to htmx, which
  `<levee-failure>` shows, the status alone to a whole page. A load of several sends takes each value with `.OrFail()`,
  which ends the render the same way (`var notes = await Platform.SendAsync(new ListNotes(Tenant), ct).OrFail();`).
- **A post's refusal** is its form's `Refused`: a validation failure, the platform's or the web's own
  (`return Refuse("text", "Write something first.");`), answered 422 ([Failures and 422](#failures-and-422)).
- **What a live page's stream pushes** renders through the same load, as the page's caller, with its session's token
  while it holds
  ([Live pages](#live-pages)); so does a fragment a page renders inline, as its region's first paint
  ([below](#what-a-region-shows-first)).
- **A fragment that sends nothing** (a form the web refuses on its own, a post that only raises an event) stays a plain
  component, its work in `OnInitialized`, which nothing renders before. The `HttpContext` is a cascading parameter, as in
  any component rendered statically; `Fragment<TData>` has it as `Http`.

The list the page above shows, as a fragment:

<!-- snippet: web-fragment -->
```razor
@attribute [Fragment("/{tenant}/notes/list")]
@inherits Fragment<IReadOnlyList<NoteView>>
@inject LeveeClient Platform

<ul class="flex flex-col gap-2">
    @foreach (var note in Data)
    {
        @* Its id is the note's, which a push's morph matches the row by. *@
        <li id="@($"note-{note.Id}")" class="rounded-card bg-card p-4 text-card-foreground shadow-card">
            <p>@note.Text</p>
            <NoteTime At="@note.CreatedAt" />
        </li>
    }
</ul>

@code {
    [Parameter, EditorRequired] public string Tenant { get; set; } = "";

    // Sent as the page's caller before the list renders: the markup reads Data, loaded; a failure is answered as the browser should see it.
    protected override Task<Result<IReadOnlyList<NoteView>>> LoadAsync(CancellationToken ct) =>
        Platform.SendAsync(new ListNotes(Tenant), ct);
}
```
<!-- end-snippet -->

Levee.Web's components wire htmx to a fragment and to the page's stream, and own the target, the trigger and the swap:

| Component | Writes | For |
|---|---|---|
| `<HxRegion Get="@NoteList.For(Tenant)">` | `hx-get`, `hx-trigger="load, levee:refresh consume"`, `hx-swap="morph:innerHTML"` | a part of the page that fetches itself into itself, so it stays the element that fetches, its trigger with it; again when it's [refreshed on purpose](#a-region-refreshed-on-purpose) |
| `<HxRegion ... Push="@NoteEvents.Changed">` | `sse-swap="notes"` | the same, kept up to date by what its page's stream pushes, the fragment rendered on the server; its first paint (`Rendered="true"`, or its content) is pushed again as the stream opens only if it changed since, and without one its stream fills it as it opens |
| `<HxRegion ... Live="@NoteEvents.Changed">` | `hx-trigger="sse:notes, levee:refresh consume"` (and `load` without a first paint) | the same, fetched again on its page's stream's signal ([which, when](#live-pages)) |
| `<HxRegion ... Rendered="true" />` | `hx-get`, `hx-trigger="levee:refresh consume"` | a region whose first paint is its fragment itself, rendered with the page, which it never fetches as it's shown, only when it's refreshed; with `Push` or `Live`, that live region's first paint ([below](#what-a-region-shows-first)) |
| `<HxLive Stream="@($"/{Tenant}/notes/live")">` | `hx-ext="sse"`, `sse-connect` | the page's one stream, which every region and feed inside follows; its URL says what each pushed region's first paint loaded (`levee-seen`) |
| `<HxFeed Html="@ReplyEvents.Written">` | `sse-swap`, `hx-swap="beforeend"` | an element each piece of HTML the stream makes as it goes is added to the end of (a reply as it's written) |
| `<HxForm Post="@SaveNote.For(Tenant)">` | `hx-post`, `hx-target="this"`, `hx-swap="outerHTML"` | a form answered in its own place, a 422 as a success; `On="sorted"` sends it on an element's event instead of its submit |
| `<HxButton Post="@Archive.For(note.Id)" Confirm="...">` | `hx-post`, `hx-target` its region, `hx-swap="morph:innerHTML"` | a button that sends one thing and morphs the region it's in with what that region is after it |
| `<HxLink Href="/orders?tab=billing">` | `href` under the mount, `hx-boost="true"`, `hx-swap="innerHTML show:none"` | a link to a page of the web's that keeps the reader's place: a tab ([Moving between pages](#moving-between-pages)) |

Each is given what isn't htmx's (`class`, `id`); given `hx-get`, `hx-target`, `hx-swap` or `sse-swap` itself, it refuses
to render, and the build refuses the attribute first
([LEVEE035](rules.md#levee035-htmx-is-wired-by-leveewebs-components-to-typed-fragments)). What stays the markup's own
is `hx-target="this"` and `hx-target="closest x-tag"` naming an element of the web's.

**Held:** htmx is wired only by Levee.Web's components, to a fragment's typed URL
([LEVEE035](rules.md#levee035-htmx-is-wired-by-leveewebs-components-to-typed-fragments)); a component loads what it
shows before it renders ([LEVEE036](rules.md#levee036-a-component-loads-what-it-shows-before-it-renders)); a post's other
parameters are its form's fields ([LEVEE158](rules.md#levee158-a-post-fragments-parameters-are-its-forms-fields)); and a
route value no parameter binds refuses the start ([startup checks](reference/startup-checks.md#webs)).
**You decide:** the fragment's route, the operation it loads, and its markup.

### What a region shows first

One of three, which Levee can't tell apart, so the page says which:

- **A placeholder,** its content, until the fragment it fetches once it's shown arrives: what a page shows that waits on
  the platform ([A page that waits on the platform](#a-page-that-waits-on-the-platform)).
- **What the page already has,** on a live region: its content, pushed again as the stream opens only if it changed since
  (`Push`), or fetched again on the stream's signal (`Live`), once as it follows and on each change.
- **The fragment itself,** rendered with the page: `Rendered="true"`, and no content.

<!-- snippet: web-region-rendered -->
```razor
@page "/{tenant}/overview"

<main class="mx-auto flex max-w-2xl flex-col gap-4 p-4">
    <h1 class="font-heading text-2xl font-semibold">Overview</h1>
    @* The chart is the first paint, rendered with the page: the region fetches itself again only when it's refreshed. *@
    <HxRegion Get="@NoteActivity.For(Tenant)" Rendered="true" class="rounded-card bg-card p-4 text-card-foreground" />
    @* Here so a save's answer has the chart to refresh (SaveNote). *@
    <NoteForm Tenant="@Tenant" />
</main>

@code {
    [Parameter] public string Tenant { get; set; } = "";
}
```
<!-- end-snippet -->

A rendered region renders `Get`'s component itself, given the values its `For` was given, so the page never writes the
fragment twice. It loads inside the page's request, as the page's caller, before the page is sent: a failed load is the
page's failure (the status alone to a navigation, the problem to htmx), the fragment sees the page's route and htmx
headers, and a response header it sets is the page's. A plain one's one trigger is Levee's own event, so it asks for
itself only when it's [refreshed on purpose](#a-region-refreshed-on-purpose), never on a click (htmx fetches a `<div>`
with no trigger on a click, which bubbles from every button inside); it stays the region an `<HxButton>` inside morphs.
With `Push` or `Live` it's that live region's first paint, as a live page writes it
([Live pages](#live-pages)). Content beside it would never show, so the region refuses it as it renders, and the build
refuses it first ([LEVEE179](rules.md#levee179-a-rendered-region-is-its-fragment-alone)).

### A region refreshed on purpose

A region fetches itself again on Levee's own event, `levee:refresh`, the nearest region only: a write's answer names
the regions it changed, wherever the page shows them, and the page fires it on a region or anything inside it.

<!-- snippet: web-region-refreshed-by-a-write -->
```razor
// The overview's chart counts what was just written: its region, wherever the page shows it, fetches itself again.
Http.Response.RefreshRegion(NoteActivity.For(Tenant));
```
<!-- end-snippet -->

<!-- snippet: web-region-refreshed-from-the-page -->
```ts
// Back on the tab, the region the chart is in fetches what changed while it was hidden, morphing in newer points.
this.on(document, 'visibilitychange', () => {
  if (document.visibilityState === 'visible') htmx.trigger(this, 'levee:refresh');
});
```
<!-- end-snippet -->

- **A write's answer** names a region by the fragment it shows, `Http.Response.RefreshRegion(NoteActivity.For(Tenant))`:
  each region showing that URL refreshes once the answer arrives, whatever the answer swaps (a 204's included), and
  even if what sent it is gone by then. A page that doesn't show it does nothing, so a fragment answering on several
  pages names it on all of them. Calls add up, with `Trigger`'s; the app's own events still fire where the request
  came from. A post fragment's URL is refused as it's named: no region fetches one.
- **The page** fires it with `htmx.trigger(element, 'levee:refresh')` (`import { htmx } from 'levee'`), on the region
  or inside it: the nearest region around it refreshes, and one around that doesn't.
- **A pushed region doesn't refresh,** since what it fetched could land after a newer push: its stream keeps it. A
  refresh fired inside one is the refreshing region's around it, if there is one.
- **What overlaps a write is read again.** A refresh in flight as a button inside posts, or two buttons' answers, can
  land in any order; once the last write into the region ends, a region whose requests overlapped it fetches itself
  once more, so it ends as the platform is now. A write alone answers with the region as it is after it, and nothing
  else is fetched.

## Events a response raises

What a response tells the page beside its HTML (a toast, that a note was saved) is an event, fired where the request came
from and bubbling to the document: an `HxEvent<TDetail>`, declared once in the web or its shared Web project, its detail
a record. The page's stream's events are `SseEvent`s, named once the same way:

<!-- snippet: web-live-event -->
```csharp
/// <summary>The notes page's events, named once for the side that sends them and the side that follows them.</summary>
internal static class NoteEvents
{
    /// <summary>The page's stream's: the list, pushed as it changes.</summary>
    public static SseEvent Changed { get; } = new("notes");

    /// <summary>A response's, to the element that says what was saved.</summary>
    public static readonly HxEvent<NoteSaved> Saved = new("note-saved");
}

/// <summary>What a save tells the page: a record of what TypeScript reads as it's sent, typed for it by the build.</summary>
internal sealed record NoteSaved(Guid Id, string Text, DateTimeOffset At);
```
<!-- end-snippet -->

A fragment raises one typed, `Http.Response.Trigger(NoteEvents.Saved, new NoteSaved(...))` (calls add up into one
`HX-Trigger`), and the build writes each event the web and its shared Web projects declare into `ui/.levee/events.d.ts`,
its detail's members camelCase as they're sent, so an element's listener is typed by the same declaration:

<!-- snippet: web-event-element -->
```ts
import { LeveeElement } from 'levee';

/** Says what the last save wrote: the note-saved event a response raises, its detail typed by the build from NoteSaved. */
export default class XSaved extends LeveeElement {
  protected connected(): void {
    const output = this.querySelector('output');
    if (output === null) return;
    this.on(document, 'note-saved', (event) => {
      const at = new Date(event.detail.at);
      output.textContent = `Saved "${event.detail.text}" at ${at.toLocaleTimeString(document.documentElement.lang)}.`;
    });
  }
}
```
<!-- end-snippet -->

- **A detail is a record** of what TypeScript reads as it's sent: text, a number, a `Guid` or a date (as text), `true` or
  `false`, a list, a record of the same, any of them nullable. Anything else (an enum, a dictionary, an `object`), a
  member sent as `target` or `elt` (htmx's own), a detail that isn't a record, or a name that isn't a constant, the build
  refuses ([LEVEE035](rules.md#levee035-htmx-is-wired-by-leveewebs-components-to-typed-fragments)). An event with
  nothing to say is an `HxEvent`, raised with `Trigger(NoteEvents.Cleared)`.
- **Levee's own** are `LeveeEvents`: a toast is `Http.Response.Trigger(LeveeEvents.Toast, new ToastDetail("Saved."))`,
  shown by the layout's `<levee-toasts>`, its `Kind` the toast's `data-kind`.
- **Written as the web compiles,** by Levee's generator and copied into `ui/.levee` with the runtime, never committed:
  `tsconfig.base.json` includes it, so `tsc` checks a listener against the server's record. The web's build runs that
  check, once the compile has written the events, so `event.detail.titel` for a record's `Title` fails `dotnet build`,
  `dotnet levee check` and `dotnet publish` ([Scripts as elements](#scripts-as-elements)).

**Held:** a detail is a record of what TypeScript reads, and an event's name a constant
([LEVEE035](rules.md#levee035-htmx-is-wired-by-leveewebs-components-to-typed-fragments)); a listener is typed by the
record, checked by `tsc` in the web's build. **You decide:** each event's name and detail, and which elements listen.

## Several webs, and the shared Web project

An app has as many webs as it serves, each a project of the `Web` role with its own `ui/`, its own layout and, when it
looks different, its own `LeveeTheme`. `dotnet levee new` takes the webs an app starts with, and
`dotnet levee generate web` adds one: its Vite project, a page sending an operation, a form answering a 422, an element,
and its tests in the app's BrowserTest project (`tests/<Name>.BrowserTests`, made with the first web), one rendering them
against the platform stubbed on the wire and one opening the home page in Chromium
([Three test projects](testing.md#three-test-projects)); `dotnet levee generate live` adds a live page to it ([Live pages](#live-pages)),
`generate action` a button on a live list's rows, and `generate form` a form sending an operation
([Failures and 422](#failures-and-422)).

What every web of the app shares (the handler that forwards the browser's credentials, the client's registration, a
component they all render) goes in a Web project of the app's own, a library of the same role that each web references:
a web references Kernel, Contracts, Client and other Web projects, and only a test or another web references it
([LEVEE002](rules.md#levee002-a-role-references-only-what-it-may)). The first web `generate web` writes also writes it,
`src/<App>.Web`: the theme, the handler, the page-wide elements in a component (`<PageWide />`), and an element more than
one web shows, in its own `ui/src/elements`. Each web's Vite loads the shared project's elements by tag beside its own and
holds them to the same rules, builds the images beside its components ([A component's images](#a-components-images)),
and Tailwind scans its markup; a web's tag resolves against both, and a shared element no
web shows is refused where it's defined
([LEVEE027](rules.md#levee027-every-elements-tag-has-its-file-and-every-element-file-its-tag)). An element one web shows
stays that web's.

An app's webs are one pnpm workspace: `pnpm-workspace.yaml` at the app's root lists each web's `ui/` (and the shared
project's, once it has a `package.json` of its own), and the root's `package.json` pins pnpm (`packageManager`), so
corepack runs that one. One install at the root is every web's, from one `pnpm-lock.yaml` there, committed with the code.
`generate web` adds each web to it.

A shared element's npm dependency (a date library an element every web shows imports) goes in the shared project's own
`ui/package.json`, a member of the workspace: `generate web` adds `src/<App>.Web/ui` to it when that file is there (add
it to `pnpm-workspace.yaml` by hand when the webs are already written), and the install at the root links the package
where the shared element's import finds it, for each web's Vite and its typecheck alike. A `package.json` doesn't make
the shared project a web: a web is a project whose `ui/` has a Vite config (`vite.config.ts`), so the shared project's
elements are still held where they're defined, against the markup of the webs beside it.

Each web's calls say which web sent them: product events' `ui.web` is its application name
(`IHostEnvironment.ApplicationName`, its assembly's unless it's set), beside the page's route template and the htmx
trigger ([Product events](events.md#two-sources)).

### A module's operations

A module of the app's own (its operations in a Contracts project of its own) is sent through the same client as the app's:
the web references the module's Contracts project beside the app's, and its `LeveeWebCatalog` holds the public operations
of both, composed from the catalog each Contracts project publishes, so `SendAsync` and a fragment send a module's
operation as they do the app's. An operation two of them name fails the web's build
([LEVEE103](rules.md#levee103-operation-names-are-unique)). A client given one Contracts project's `LeveeCatalog`
where the web references several would refuse the others' operations as they're sent, so the build refuses it
([LEVEE188](rules.md#levee188-a-webs-client-sends-every-contracts-catalog-it-references)).

A web that runs gets its `LeveeWebCatalog`; the shared Web project gets none, since it can't know which webs reference
it. When it holds the client's registration, it takes the catalog as a parameter, and each web passes its own
(`builder.Services.AddPlatform(LeveeWebCatalog.Catalog, platform)`):

<!-- snippet: web-shared-client -->
```csharp
public static IServiceCollection AddPlatform(this IServiceCollection services, OperationCatalog catalog, Uri platform)
{
    services.AddLeveeClient(catalog, http => http.BaseAddress = platform).AddHttpMessageHandler<ForwardAccessToken>();
    return services.AddTransient<ForwardAccessToken>().AddHttpContextAccessor();
}
```
<!-- end-snippet -->

## The dev loop

One command to a signed-in page: `dotnet levee dev` at the app's root, with Docker running and nothing configured. It
installs the webs' packages, builds, starts the app's development Postgres and sets it up as its owner would (the roles,
Levee's schema, Oxbow's tables, the app's migrations, the grants: [Postgres](postgres.md#in-development)), gives the Host
its connection strings, and runs the Host and every web under `dotnet watch`. Once each listens it lists where; open a
web, sign in at its `/sign-in` (the path its `Program.cs` names) with a subject, and a page sends that person's operations through the Host, in the
tenants their memberships name, on that database. It says what it did to the database in one line:

```text
Postgres: levee-acme-billing-dev-3f9c2a71b0d4 on 127.0.0.1:5433, database acme_billing, made, migrated (Oxbow's tables installed, 1 migration applied, app and jobs granted); Host connects as app, its jobs as jobs. Its owner is postgres, password levee. dotnet levee dev --reset-database starts it empty; dotnet levee dev down stops it.
```

`dotnet watch` on one web is the development command too. In Development the host runs the web's Vite (installing when its
`node_modules` has no Vite, where its lockfile is, with the manager it names) and serves it from its own origin under
`/_vite/`, its HMR websocket included: a change to a `.razor` file reloads the page through `dotnet watch`, a change to
a script or a stylesheet through Vite. Vite's output is the host's log, and it stops with the host. `dotnet levee dev`
runs every Host and web of the app, installing first, once at the root, what any web is missing, so no two hosts
install the workspace together, and starting each watch once the one before it has built, so no two start by building the
projects they share together ([the CLI](reference/cli.md)). On macOS, a `dotnet watch` that can't start a file watcher
(many worktrees' `dev` at once, or watches left running) warns without end and never builds:
`DOTNET_USE_POLLING_FILE_WATCHER=1` where `dev` runs ([the decision](decisions/dev-with-many-worktrees-on-macos.md)).

A web maps its fragments as it starts, and again the same way on each hot reload: a `[Fragment]` component `dotnet watch`
adds, or a route or parameter it changes, answers without a restart. A change the start would refuse (a route value no
`[Parameter]` binds, a route, a constraint or a regex pattern ASP.NET's routing can't read) is logged with its `Fix:`, mapping nothing of
it: the last mapping that held stays in service, each fragment at its route and bindings as they were then, until a save
fixes it
([the decision](decisions/a-new-fragment-mapped-as-it-hot-reloads.md)).

No port is fixed. Each process `dev` runs listens on its own: `--port Site=5101`'s, else the one its
`launchSettings.json`'s `applicationUrl` names, else the one it had last time (remembered in the app's
`.levee/dev-ports.json`, which ignores itself) while it's free, else a free one from 5100 up, past what macOS holds
(AirPlay's 5000 and 7000). A port named on purpose that's taken refuses the run, naming what holds it; a remembered one
that's taken moves, and the list says so. Each web is given the Host's URL as its `Levee:Platform` (the environment
variable `Levee__Platform`), and as its `Identity:Authority` where the Host references Levee.Identity.Host, each Host and the Tool every web's as `Levee:Webs:<Web>` (`Levee:Webs:Site`: its redirects
at sign-in, its links, its CORS) and every listening Host's, its own too, as `Levee:Hosts:<Host>` (`Levee:Hosts:Api`, for
a gateway calling the API, a worker calling the platform), and once every process listens, `dev` lists where to open
each. A web or Host `dev` doesn't run this time has the URL `dev` last gave it (kept in `.levee/dev-urls.json`), else the
one its `launchSettings.json` names, unless `dev` has given that port to something else; with neither, `dev` sets none,
and what the Host's own settings say stands ([webs'](decisions/dev-gives-each-host-every-webs-url.md),
[Hosts'](decisions/dev-gives-each-host-every-hosts-url.md)). The scaffold's
`applicationUrl` is `http://127.0.0.1:0`: a project run alone (`dotnet watch` on it) takes a free port and logs it, and
a web run alone without `Levee:Platform` set refuses to start, saying to set it (`"Levee": { "Platform": "..." }` in
`appsettings.Development.json`).

A Host that doesn't listen, a Worker (`Microsoft.NET.Sdk.Worker`, or a Host on `Microsoft.NET.Sdk.Web` that runs only
background services and sets `<LeveeDevListens>false</LeveeDevListens>`), gets no port: it's up once its host logs
`Application started.`, and the list says it's `running (no HTTP)`. A web is given the URL of the one Host that listens; beside several, which one's catalog it calls isn't `dev`'s to
choose, so it's given none, and `dev` says so for a web whose own settings don't set `Levee:Platform`.
A generic host reads `DOTNET_ENVIRONMENT` alone, so where that's unset `dev` sets it for the Host, to the
`ASPNETCORE_ENVIRONMENT` given, else `Development`; a Host that listens is given `ASPNETCORE_ENVIRONMENT=Development`
where neither is set ([the decision](decisions/dev-runs-a-host-that-doesnt-listen.md)). Each is read in any spelling of
its name, as the host's configuration reads it: a `DOTNET_environment` inherited or in a launch profile is set.

The setting is in Levee's own section because every environment variable a build runs with is an MSBuild property too:
a web given a bare `Platform`, MSBuild's CPU platform, builds into `bin/http:/localhost:5100/` and doesn't start. No
variable `dev` sets is named as a property MSBuild or the SDK reads.

What fails before it's up is reported at once, apart from the lines around it: the project, its exit code (an
HRESULT in hex too) and its last 20 lines but an exception's frames, with a `Fix:`. A web or Host whose app exits
under its watch before it listened (or, not listening, started), or whose build fails, leaves the rest running, since
the watch builds and starts it again on the save that fixes it. A `dotnet watch` that itself ends before its process
was up stops the rest, and `dev` exits with its code, since nothing would start it again. One that ends after it was up
is said, and the rest go on. An app that exits once it was up (stopped, killed) waits on its watch, which starts it again
on the next save of a file it builds: `dev` passes `--non-interactive`, so there's no Ctrl+R.

`dotnet levee check` runs beside `dev`: its builds go to `bin/levee-check` and `obj/levee-check`, so they never race the
watches' builds of the same projects in `bin` and `obj`.

The lockfile is the nearest from the web's `ui/` up to the app's root (the directory with its solution), and names the
manager: `pnpm-lock.yaml` pnpm's, `package-lock.json` npm's, `yarn.lock` yarn's, so an app on npm keeps it; with none,
pnpm. Development installs as you would by hand (`pnpm install`), bringing the lockfile up to date with a web just
added; a publish installs exactly what it says.

`dotnet publish` builds the assets: the package's `LeveeWebBuildUi` target installs from the lockfile
(`pnpm install --frozen-lockfile` at the root, once for every web a build publishes), checks the web's TypeScript
(`tsc --noEmit -p ui/tsconfig.json`, since Vite strips types without checking them) and runs the web's own
`vite build` into `wwwroot/dist`, whose files are named for their content and served cached for good. A Dockerfile with
a Node stage of its own sets `LeveeWebSkipUi=true` and copies `wwwroot/dist` in; that stage installs at the root, from
its `package.json`, `pnpm-workspace.yaml` and `pnpm-lock.yaml` (`corepack enable`, then
`pnpm install --frozen-lockfile`). Outside Development, a web starts only with Vite's manifest, its entries and every
file they link ([startup checks](reference/startup-checks.md#webs)). Where Vite runs, its port and how long the host
waits for it are [`LeveeWebOptions`](reference/options.md#leveeweboptions).

Both are Levee's paths, served before any sign-in or middleware of the app's: `/_vite/` in Development, ahead of the
whole pipeline, and `/dist/` everywhere else, where only the build answers (`.vite/`, its manifest, never), beneath the
web's mount as routing finds it, its literal prefix outranking any page's parameters, and answered at once. Each is the
app's to move where the web composes, `AddLeveeWeb(o => o.Paths.Assets = "/static/web")` (and `o.Paths.DevelopmentAssets`
for Vite's), the build still written to `wwwroot/dist`. A page whose route begins with parameters (`/{org}/{project}/{mode}`)
never matches what it links, its `[Authorize]` never challenges it and the app's middleware never reads it as a page; a
literal route of the app's own beneath the prefix this environment serves refuses the web's start, naming where to move it. Nor does
the app's response compression see them: compress them at the proxy or CDN in front of the web ([the
decision](decisions/a-webs-assets-ahead-of-its-routes.md)).

The Vite project, `ui/` beside the project file:

<!-- snippet: web-vite -->
```ts
import tailwindcss from '@tailwindcss/vite';
import { defineConfig } from 'vite';
import levee from './.levee/vite.js';

// Levee's plugin, copied into ui/.levee by the build: the entries, the runtime as 'levee', and the scripts' rules.
export default defineConfig({ plugins: [levee({ scriptBudget: 80 }), tailwindcss()] });
```
<!-- end-snippet -->

`ui/src/main.ts` imports the runtime and nothing else (`import 'levee';`); `ui/src/main.css` imports the theme
(`@import "../.levee/theme.css";`). They're the web's one script entry and one stylesheet, which `<ViteAssets />` links on
every page.

## Scripts as elements

A page's script is an element: a file of `ui/src/elements` named for its tag, default-exporting a class that extends
`LeveeElement`, around markup the server rendered:

<!-- snippet: web-element -->
```ts
import { LeveeElement } from 'levee';

const units: readonly (readonly [Intl.RelativeTimeFormatUnit, number])[] = [['day', 86_400], ['hour', 3_600], ['minute', 60], ['second', 1]];

/** The time the server rendered, said relative to now ("3 minutes ago") while the page is open; the server's text without script. */
export default class XAgo extends LeveeElement {
  // It rewrites the server's text, so a morph that brings the list up to date leaves what it wrote.
  static override readonly owns = 'children';

  protected connected(): void {
    const time = this.querySelector('time');
    const at = Date.parse(time?.dateTime ?? '');
    if (time === null || Number.isNaN(at)) return;
    const relative = new Intl.RelativeTimeFormat(document.documentElement.lang, { numeric: 'auto' });
    const say = (): void => {
      const seconds = Math.round((at - Date.now()) / 1000);
      const [unit, size] = units.find(([, size]) => Math.abs(seconds) >= size) ?? ['second', 1];
      time.textContent = relative.format(Math.round(seconds / size), unit);
    };
    say();
    // Ends with the connection: a swap that takes the element away stops it.
    this.every(30_000, say);
  }
}
```
<!-- end-snippet -->

<!-- snippet: web-element-markup -->
```razor
@* The server renders the time; <x-ago> says it relative to now, and owns what it wrote, so a morph leaves it. *@
<x-ago class="text-sm text-muted-foreground">
    <time datetime="@At.ToString("O", CultureInfo.InvariantCulture)">@At.ToString("u", CultureInfo.InvariantCulture)</time>
</x-ago>
```
<!-- end-snippet -->

- **The loader** is the only thing that defines an element: it loads a tag's module the first time a page shows it,
  however the tag arrived (the first paint, a swap, a cloned template, a history restore, a morph that moves it). A tag
  with the web's elements' prefix and no file is a typo, refused by the build
  ([LEVEE027](rules.md#levee027-every-elements-tag-has-its-file-and-every-element-file-its-tag)); a web's first element
  can name its prefix beforehand with `<LeveeElementPrefix>`.
- **Its type is the build's.** Every element the web shows, its own and its shared Web projects', is declared by each
  build in `ui/.levee/elements.d.ts`, its tag typed as its file's class
  (`'x-ago': InstanceType<typeof import('../src/elements/x-ago').default>`), which `tsconfig.base.json` includes: so
  `document.querySelector('x-ago')` is an `XAgo`, in an element and in any other script, a misspelled tag in
  `querySelector<'x-agp'>` fails `tsc`, and an element file declares nothing of its own
  ([LEVEE030](rules.md#levee030-an-element-file-default-exports-its-element-named-for-its-tag)).
- **A connection's work ends with it.** `connected(signal)` runs each time the element joins the page, and everything it
  sets up through `this.on`, `this.every`, `this.later` and `this.observe`, or with `signal`, ends when it leaves. A morph
  that only moves it isn't leaving: where the browser has `moveBefore`, which the morph uses, the connection is kept
  (`connectedMoveCallback`); where it doesn't, the move ends it and `connected` runs again.
- **A morph keeps what the client owns.** One policy for every element: the attributes its `data-client-owned` names
  (`hidden aria-expanded`), or its children when it names `children`, are left as the browser has them; the server
  renders the rest. An element that owns something whatever its markup says declares it in its class,
  `static override readonly owns = 'children'`, which it writes into its `data-client-owned` as it connects
  ([Libraries in an element](#libraries-in-an-element)). What the reader is typing is theirs too: the control they're in
  (an input, a textarea, a select, an editable element) keeps its value; everything else on it, and on a focused button
  or link (its label, its URL), is the server's.
- **What spans the page is an element in the layout:** `<levee-toasts>` (a response's `LeveeEvents.Toast`), `<levee-failure>` (a
  request refused, or a live page closed) and `<levee-focus>` (focus after a swap), each filled from markup the layout
  renders.

What an element never does, each refused with its LEVEE id by the web's `dotnet build` (so `dotnet levee check`, and
the editor's build) and by Levee's Vite plugin as it serves and bundles: work at its
module's top level ([LEVEE028](rules.md#levee028-a-webs-module-only-declares)), `customElements.define` by hand
([LEVEE029](rules.md#levee029-elements-are-defined-only-by-levees-loader)), a file not shaped as its tag
([LEVEE030](rules.md#levee030-an-element-file-default-exports-its-element-named-for-its-tag)), HTML of its own or a
shadow root ([LEVEE031](rules.md#levee031-an-element-enhances-markup-never-renders-its-own)), a fetch htmx didn't make
([LEVEE032](rules.md#levee032-an-element-fetches-only-through-htmx)), a document or window listener without its
connection's signal ([LEVEE033](rules.md#levee033-a-global-listener-ends-with-its-connection)), or a stylesheet
imported from a script ([LEVEE026](rules.md#levee026-a-webs-styles-are-tailwinds-linked-in-the-head)). Each is held
however the global is reached: `const d = document`, `const get = globalThis.fetch`, `this.ownerDocument`; a package's
own code, under `node_modules`, isn't held. A page's script, its entry and the elements its tags load (its own, its
layouts', and those of the components it renders and the fragments it loads or its stream pushes), stays within the
web's budget ([LEVEE034](rules.md#levee034-a-pages-script-stays-within-its-budget)), which needs the bundle, so only
`vite build` (and `dotnet publish`) holds it.

The build runs the script rules over the web's `ui/src` and its shared projects' with Node.js, from the web's installed
packages (Vite's parser), again only when a script changed. Without Node.js on the build's PATH, or before the
packages are installed, it warns that they didn't run (`LeveeWebScripts`) and says how to fix it, and
`dotnet levee check` isn't green until they have; `<LeveeWebCheckScripts>false</LeveeWebCheckScripts>` turns them off
for a web whose scripts something else holds (its own `vite build` in CI).

The same build typechecks them: `tsc --noEmit -p ui/tsconfig.json`, with the web's own TypeScript from its packages,
after the compile has written the web's events (`ui/.levee/events.d.ts`) and its elements (`ui/.levee/elements.d.ts`),
so a listener is held to the record the server sends now and a queried element to its class. Each error is TypeScript's,
at its file and line
(`x-saved.ts(6,39): error TS2551: Property 'titel' does not exist on type '{ readonly title: string; }'. Did you mean 'title'?`),
with no LEVEE id; `dotnet levee check` lists them beside Levee's findings and isn't green until they're gone, and
`dotnet publish` runs it before `vite build`. It runs again only when what it reads changed (the scripts,
`ui/tsconfig.json`, the events, the elements), is turned off with the script rules, and, like them, warns
(`LeveeWebScripts`) when it can't run: no `typescript` among the web's packages, or no `ui/tsconfig.json`. The
scaffold's `tsconfig.json` extends `.levee/tsconfig.base.json`, which is `strict` (with `noUncheckedIndexedAccess` and
`exactOptionalPropertyTypes`), and an event's detail is typed member by member, so a misspelled member is an error, not
an `any`.

**Held:** by the web's build and Levee's Vite plugin: a tag and its file
([LEVEE027](rules.md#levee027-every-elements-tag-has-its-file-and-every-element-file-its-tag)), a module that only
declares ([LEVEE028](rules.md#levee028-a-webs-module-only-declares)), the loader alone defining
([LEVEE029](rules.md#levee029-elements-are-defined-only-by-levees-loader)), a file shaped as its tag
([LEVEE030](rules.md#levee030-an-element-file-default-exports-its-element-named-for-its-tag)), no HTML of its own
([LEVEE031](rules.md#levee031-an-element-enhances-markup-never-renders-its-own)), no fetch but htmx's
([LEVEE032](rules.md#levee032-an-element-fetches-only-through-htmx)), a global listener ended with its connection
([LEVEE033](rules.md#levee033-a-global-listener-ends-with-its-connection)), and, bundled, a page's budget
([LEVEE034](rules.md#levee034-a-pages-script-stays-within-its-budget)); `tsc` checks each against the build's types.
**You decide:** the elements, their prefix, what each owns, and the budget.

## Libraries in an element

A library that runs in the browser (a chart, a sortable list, a date picker) is an element's: imported by its file,
started in `connected(signal)` on the markup the server rendered, and stopped as the signal aborts. What it builds or
changes, a morph would bring back to the server's markup, so the element says what's its own.

A library that draws what the server can't (Chart.js on a canvas) owns its element's children, and the server sends what
changes through an attribute the element observes:

<!-- snippet: web-chart -->
```ts
import { BarController, BarElement, CategoryScale, Chart, LinearScale } from 'chart.js';
import { htmx, LeveeElement } from 'levee';

interface Point {
  readonly label: string;
  readonly value: number;
}

const points = (element: HTMLElement): readonly Point[] => JSON.parse(element.dataset['points'] ?? '[]') as Point[];

/** A bar chart of the points the server rendered in data-points, drawn by Chart.js on the canvas the server rendered. */
export default class XChart extends LeveeElement {
  // Chart.js sizes and draws the canvas: a morph that brings the page up to date leaves it, and brings data-points instead.
  static override readonly owns = 'children';

  static readonly observedAttributes = ['data-points'];

  #chart: Chart<'bar'> | null = null;

  protected connected(signal: AbortSignal): void {
    // Chart.js's registry is global and registering again changes nothing, so it's done as the element starts, never at
    // the module's top level (LEVEE028).
    Chart.register(BarController, BarElement, CategoryScale, LinearScale);
    const canvas = this.querySelector('canvas');
    if (canvas === null) return;
    const drawn = points(this);
    const chart = new Chart(canvas, {
      type: 'bar',
      data: { labels: drawn.map((p) => p.label), datasets: [{ data: drawn.map((p) => p.value) }] },
      options: { animation: window.matchMedia('(prefers-reduced-motion: reduce)').matches ? false : {} },
    });
    this.#chart = chart;
    signal.addEventListener('abort', () => {
      chart.destroy();
      this.#chart = null;
    });
    // Back on the tab, the region the chart is in fetches what changed while it was hidden, morphing in newer points.
    this.on(document, 'visibilitychange', () => {
      if (document.visibilityState === 'visible') htmx.trigger(this, 'levee:refresh');
    });
  }

  /** The server's newer points, from a morph: the same chart, redrawn. */
  attributeChangedCallback(): void {
    const chart = this.#chart;
    if (chart === null) return;
    const drawn = points(this);
    chart.data.labels = drawn.map((p) => p.label);
    const [series] = chart.data.datasets;
    if (series !== undefined) series.data = drawn.map((p) => p.value);
    chart.update();
  }
}
```
<!-- end-snippet -->

<!-- snippet: web-chart-markup -->
```razor
@* The server renders the points and the canvas; <x-chart> draws them, and a morph brings it newer points. *@
<x-chart data-points="@Points" class="block h-64">
    <canvas role="img" aria-label="Notes written each day"></canvas>
</x-chart>
```
<!-- end-snippet -->

A library that rearranges what the server rendered (SortableJS reordering a list) owns nothing: it sends what the reader
did at once, through htmx, so what the server renders next is what the reader made. An attribute it leaves on the
server's markup is named where it is (`data-client-owned="draggable"` on each item):

<!-- snippet: web-sortable -->
```ts
import { htmx, LeveeElement } from 'levee';
import Sortable from 'sortablejs';

/**
 * A list the reader reorders by dragging, around the list the server rendered inside a form: each drop sends the order
 * (the form's fields, as the list now holds them) with htmx, so what the server renders next is the order the reader made.
 */
export default class XSortable extends LeveeElement {
  protected connected(signal: AbortSignal): void {
    const list = this.querySelector('ul, ol');
    const form = this.closest('form');
    if (!(list instanceof HTMLElement) || form === null) return;
    const sortable = Sortable.create(list, { animation: 150, onEnd: () => htmx.trigger(form, 'sorted') });
    signal.addEventListener('abort', () => sortable.destroy());
  }
}
```
<!-- end-snippet -->

<!-- snippet: web-sortable-markup -->
```razor
@* Each drop posts the order (On: the event that sends it). Sortable leaves draggable on the item it moved, which the item names, so a morph leaves it. *@
<HxForm Post="@OrderNotes.For(Tenant)" On="sorted">
    <x-sortable class="block">
        <ul class="flex flex-col gap-2">
            @foreach (var note in Notes)
            {
                <li id="order-@note.Id" data-client-owned="draggable" class="cursor-grab rounded-card bg-card p-4 text-card-foreground">
                    <input type="hidden" name="id" value="@note.Id" />@note.Text
                </li>
            }
        </ul>
    </x-sortable>
</HxForm>
```
<!-- end-snippet -->

- **A library's global setup** (`Chart.register`, a locale, a plugin) runs in `connected`, where it's harmless to repeat,
  never at the module's top level, which LEVEE028 refuses: a module loads whenever a page first needs it, so its top
  level runs at no time the page chose. Setup that isn't harmless to repeat belongs to an element in the layout.
- **What the element owns,** its class declares: `static override readonly owns = 'children'` for what the library
  builds inside it, or the attributes it sets on itself (`'hidden aria-expanded'`). The element writes it into its
  `data-client-owned` as it connects, so a morph leaves it; the attributes the server still renders (`data-points`)
  reach the element through `observedAttributes`.
- **Said in development:** a morph about to put back what a script changed inside an element that doesn't own it (a
  canvas's size, a node a library added, text it wrote) is said in the console, once per element, naming the element and
  what changed. A swap's own changes aren't a script's.
- **A move keeps the library,** where the browser has `moveBefore`: a morph that reorders a list keeps each element
  connected, so a chart isn't destroyed and drawn again. Give what a morph should match an `id` (`order-@note.Id`), so
  it moves the node rather than morphing another into it.
- **Its weight is the page's:** a library's chunk loads with its element, against the budget of every page that shows
  it, in its own markup, its layouts, a component it renders, or a fragment it loads or its stream pushes
  ([LEVEE034](rules.md#levee034-a-pages-script-stays-within-its-budget)); Chart.js is about 50 KB gzipped, over the
  default 40 on its own, so a web that charts raises it, as this guide's web does for the chart its activity page's
  region loads (`levee({ scriptBudget: 80 })`, above).

## Styles and the theme

A brand is a `LeveeTheme`: every role required, so one left out doesn't compile, each color light and, when it changes,
dark:

<!-- snippet: web-theme -->
```csharp
// The brand, as the roles every page's markup is styled by (bg-primary, rounded-card); a role left out doesn't compile.
public static LeveeTheme Theme { get; } = new()
{
    Background = new ThemeColor("#ffffff", "#0b0b0f"),
    Foreground = new ThemeColor("#111827", "#f3f4f6"),
    Muted = "#f3f4f6",
    MutedForeground = "#6b7280",
    Card = new ThemeColor("#ffffff", "#16161d"),
    CardForeground = new ThemeColor("#111827", "#f3f4f6"),
    Primary = "#4f46e5",
    PrimaryForeground = "#ffffff",
    Secondary = "#e5e7eb",
    SecondaryForeground = "#111827",
    Accent = "#eef2ff",
    AccentForeground = "#3730a3",
    Destructive = "#b91c1c",
    DestructiveForeground = "#ffffff",
    Border = "#e5e7eb",
    Input = "#d1d5db",
    Ring = "#6366f1",
    RadiusControl = "0.5rem",
    RadiusCard = "0.75rem",
    FontSans = "ui-sans-serif, system-ui, sans-serif",
};
```
<!-- end-snippet -->

`<ThemeVariables>` writes it into the layout's head as CSS variables (`--theme-color-primary`), before the stylesheet,
so the first paint has every role. Levee's `theme.css` maps Tailwind's theme onto them with Tailwind's defaults removed:
`bg-primary`, `text-muted-foreground`, `rounded-card` and `shadow-card` produce what the brand says, and a palette color
(`bg-blue-500`) produces nothing. One stylesheet serves every brand, so a tenant's brand is another `LeveeTheme`. A
`LeveeTheme` is a record: a web that differs from the app's brand in a role or two derives its own,
`Brand.Theme with { Primary = new ThemeColor("#0f766e", "#14b8a6") }`, and keeps the rest. A role
of the app's own (`chart-1`) goes in `Colors`, mapped in `main.css`'s `@theme` as `theme.css` maps these.

A component's styles are Tailwind's classes in its markup; what a class can't say goes in `ui/src/main.css`. Scoped CSS
(`Component.razor.css`) is refused, since Tailwind never sees it
([LEVEE026](rules.md#levee026-a-webs-styles-are-tailwinds-linked-in-the-head)). An element is inline, as the browser
makes it, until its tag or `main.css` says otherwise (`<x-ago class="block">`).

**Held:** a role left out doesn't compile; scoped CSS and a stylesheet imported from a script fail the build
([LEVEE026](rules.md#levee026-a-webs-styles-are-tailwinds-linked-in-the-head)). A class the theme doesn't produce renders
nothing, unchecked ([held](decisions/web-design-system-class-check.md)). **You decide:** each web's `LeveeTheme`, and a
role of the app's own in `Colors`.

## A component's images

An image a component shows lives beside it: `Features/Tickets/empty-state.png` next to `TicketCard.razor`. The build
gives every component in that folder a member for it, `TicketCard.Images.EmptyState`, carrying its key and its intrinsic
size, and `<Picture>` renders it:

<!-- snippet: web-picture -->
```razor
@* empty-notebook.png is beside this file, so the build writes NoNotes.Images.EmptyNotebook, carrying its size. *@
<div class="flex flex-col items-center gap-2 p-8 text-muted-foreground">
    <Picture Image="@NoNotes.Images.EmptyNotebook" Alt="An empty notebook" Sizes="(min-width: 40rem) 20rem, 100vw" class="h-auto w-80" />
    <p>No notes yet.</p>
</div>
```
<!-- end-snippet -->

What the page gets is a `<picture>`: AVIF and WebP at each of 320, 640, 960, 1280, 1920 and 2560 pixels wide up to the
image's own width, the browser choosing by `Sizes` (the page's width unless it says otherwise), and an `<img>` in the
image's own format with its `width` and `height`, so nothing shifts as it loads. It loads as it nears the view, or first
with `Priority` (a hero). `Alt` says what it shows; `Alt=""` is an image that only decorates. Its other attributes
(`class`) go on the `<img>`; those it writes itself are refused as it renders.

- **Named by the build.** The member's name is the file's, its words capitalized (`empty-state.png` is `EmptyState`).
  Renamed or removed, the member goes, and the build fails wherever it was used. Two files that would make the same name
  (`logo.png` and `logo.svg`), or a file whose name makes none, are refused on the component
  ([LEVEE042](rules.md#levee042-a-components-image-is-shown-through-its-member)).
- **Built by the web's Vite.** `vite build` (so `dotnet publish`) encodes each image with sharp, a dev dependency of each
  web whose components have images (`pnpm add -D sharp` in its `ui/`; the build says so when it's missing), into files
  named for their content under `/dist/assets/`, served cached for good, and lists them in `.vite/images.json` beside
  Vite's manifest. An SVG, a GIF and an animated WebP are copied as they are. A JPEG is turned as its EXIF says, and its
  size is the turned one. In Development, Vite serves each file as it is, at the same size, and sharp isn't needed.
- **Its size is read from its file.** The build reads each image's header (PNG, JPEG, WebP, GIF, SVG) as it compiles;
  an SVG's is its `width` and `height` in pixels, else its `viewBox`'s. A file in a component's folder whose size can't
  be read fails the build. A resize under a running `dotnet watch` shows at once and takes its new size on the next build.
- **Only through its member.** An `<img src="empty-state.png">` in the component's markup names the file by hand, and
  the file itself is never served; a relative path in an `<img>` naming a file beside its component is that image, and
  refused ([LEVEE042](rules.md#levee042-a-components-image-is-shown-through-its-member)). So is a `ComponentImage` made
  in code. An image a page loads as it is (a favicon, a file a vendor's script asks for) goes in `wwwroot`, named from
  the root.
- **A shared Web project's images reach every web,** as its elements do: a component of `src/<App>.Web` shows the images
  beside it, and each web that references it, directly or through another Web project, builds them into its own
  `dist`.
- **At start**, outside Development, a web starts only with every image its components show built, and each of its files
  deployed ([startup checks](reference/startup-checks.md#webs)): its own project's, its root component's, and those of
  the Web projects they reference, not another web's in the same process (an application named for no assembly is held
  to the process it runs as) ([the decision](decisions/a-webs-start-held-to-its-own-images.md)).

## Menus, tooltips and disclosures

What HTML does natively takes no element: an element is for what HTML can't do. A menu, a hint the reader opens, a
panel a button shows, is a `popover` its button opens with `popovertarget`: the browser opens it, puts it above the page,
closes it on Escape or a click elsewhere, and returns focus to the button. CSS anchor positioning places it against the
button, with no script: the button names itself an anchor (`style="anchor-name: --account-menu"`), the popover names it
(`style="position-anchor: --account-menu"`) and is `anchored`, the theme's utility that puts it below the button and
flips it where it doesn't fit. Where anchor positioning isn't supported, the popover stays where the browser puts one,
centred over the page, and works the same.

<!-- snippet: web-menu -->
```razor
@* A menu: the browser opens it from its button, closes it on Escape or a click elsewhere, and keeps it above the page. *@
<button type="button" popovertarget="account-menu" style="anchor-name: --account-menu"
        class="rounded-control border border-input px-3 py-1">Account</button>
<nav id="account-menu" popover style="position-anchor: --account-menu"
     class="anchored rounded-card bg-card p-2 text-card-foreground shadow-card">
    <ul class="flex flex-col gap-1">
        <li><a href="settings" class="block rounded-control px-3 py-1 hover:bg-accent hover:text-accent-foreground">Settings</a></li>
        @* A link that does something as it's followed is never fetched ahead of it. *@
        <li><a href="sign-out" data-no-prefetch class="block rounded-control px-3 py-1 hover:bg-accent hover:text-accent-foreground">Sign out</a></li>
    </ul>
</nav>
```
<!-- end-snippet -->

A tooltip is a toggletip, a hint its button opens, so it works by touch and keyboard as well as by pointer:

<!-- snippet: web-toggletip -->
```razor
@* A hint the reader opens: a popover shown against its button, light-dismissed, with no script. *@
<button type="button" popovertarget="sync-hint" aria-label="About syncing" style="anchor-name: --sync-hint"
        class="rounded-full border border-border px-2 text-sm text-muted-foreground">?</button>
<p id="sync-hint" popover style="position-anchor: --sync-hint"
   class="anchored max-w-xs rounded-card bg-card p-2 text-sm text-card-foreground shadow-card">
    Notes save as you send them, and every open page shows them at once.
</p>
```
<!-- end-snippet -->

- **A disclosure** (more of a card, a section's details) is `<details>` and `<summary>`; **a dialog** that takes the page
  is `<dialog closedby="any">`, which its button opens with `commandfor` and `command="show-modal"`, and Escape or a
  click outside it closes, with no script, in WebKit as elsewhere ([the decision](decisions/web-dialog-light-dismiss.md)).
  Open as a modal, it's the browser's: a morph leaves it open as the reader has it, its content the server's. A nonmodal
  dialog's `open` is the server's, which a morph opens and closes as it's rendered
  ([the decision](decisions/a-dialog-open-across-a-morph.md)).
- **Each popover's id is the page's,** and so is its anchor's name: one per menu, written with the record it belongs to
  where a list repeats it (`--note-@note.Id`).
- **A morph keeps it open:** whether a popover is open isn't an attribute, so a morph that keeps its node leaves it as
  the reader has it.

## htmx's defaults

The runtime configures htmx once, for every web:

- **Nothing a response carries runs as code:** `allowEval` and `allowScriptTags` off, and Levee's own morph extension,
  since idiomorph's evaluates its configuration.
- **A response's status decides its swap:** a 2xx or 3xx is swapped, a 204 isn't; a 422 is swapped where it was asked
  for, as a form refused ([Failures and 422](#failures-and-422)); any other 4xx or 5xx isn't, and the layout's
  `<levee-failure>` shows it.
- **History comes from the server:** back and forward fetch the page again (`historyCacheSize` 0), since a snapshot can
  hold what's no longer so, or a token from before a sign-in.
- **A swapped element works at once:** `defaultSettleDelay` 0, so what's typed straight away isn't missed.
- **An element's `hx-*` is its own:** attribute inheritance is off, so no `hx-target` or `hx-swap` comes from a
  container it happens to sit in. `hx-ext` is still inherited.
- **A morph is scoped:** `hx-ext="morph"` where one is used, which `HxRegion` and `HxButton` write with
  `morph:innerHTML`; a morph with no extension around it is said in the console, and refused in development.
- **A swap is a view transition** where the browser has them (`globalViewTransitions`), but for a reader who asked for
  less motion ([Moving between pages](#moving-between-pages)); one cut short, by a newer swap or a navigation, is no page
  error.

The server's side of the conversation is `HtmxRequestExtensions` (`IsHtmx`, `WantsFragment`, `HtmxTrigger`) and
`HtmxResponseExtensions` (`Trigger`, [typed](#events-a-response-raises); `HxRetarget`, `HxReswap`, `HxLocation`,
`HxRedirect`, `HxRefresh`, `HxPushUrl`, `HxReplaceUrl`).

## Moving between pages

Two things the browser does for a web that asks, on by default, with nothing for a page to write:

- **What changes, cross-fades.** Every swap htmx makes (a morph, a boosted navigation, a fragment) runs as a view
  transition (`document.startViewTransition`) where the browser has one, and a navigation from one page to another does
  too, by `@view-transition { navigation: auto; }`, which `<ViteAssets />` writes inline as the head's first rule: the
  page a navigation arrives at has to have opted in by its first render, or Chromium skips the transition the page it
  left started, so the opt-in is never a stylesheet's, which may not have loaded by then. Neither runs for a reader
  whose system asks for less motion (`prefers-reduced-motion`), and a browser without them changes the page at once, as
  before. One swap that shouldn't animate (a list a stream refreshes every second) says `transition:false` in its
  `hx-swap`; a web turns them all off with `LeveeWebOptions.ViewTransitions`, and `<ViteAssets />` then writes no
  opt-in, only `<meta name="levee-view-transitions" content="off">` for the runtime.
- **The next page is fetched as the reader reaches for it.** `<ViteAssets />` writes the page's speculation rules: a
  same-origin link is prefetched as the pointer rests on it, or it's pressed (`moderate`), so the page it goes to is
  there by the click. Never a link marked `data-no-prefetch` or inside one, which is how a link that does something as
  it's followed (a sign-out) says so, nor one htmx sends with another verb (`hx-post`, `hx-delete`) or boosts, whose
  fetch a prefetched navigation can't serve. `LeveeWebOptions.Prefetch` turns it off, or makes it `Conservative` (as
  it's pressed) or `Eager`.

A tab that keeps the reader's place is a link to the same page with another query, `<HxLink Href="/orders?tab=billing">`:
a boosted navigation, so the server renders the page whole, as it renders it for a load, and htmx swaps its body in, the
address pushed and its title taken, with the window left where the reader was rather than scrolled to the top (a link
writing `hx-swap` by hand is refused, [LEVEE035](rules.md#levee035-htmx-is-wired-by-leveewebs-components-to-typed-fragments)).
`Href` is the page's path from the web's root, as its route is, the mount added; one that isn't a page of the web's (a
query alone, a relative path, another origin, a dot segment) refuses to render, since a boosted request is only the web
asking itself. What the page brings is swapped in as a load renders it: its regions fetch, its stream opens, and the
old page's stream closes. The document keeps the height it had until those regions are in, so a page shorter until it
has fetched never clamps the window to its top. Of two tabs clicked in turn, the page shown is the last clicked, its
address pushed, whichever answers first. Only the navigation is held to the window: a link to a fragment (`#billing`)
still goes there. Without script
it's a plain link, back and forward load the page as they always do, and it isn't prefetched, being boosted.

A Content-Security-Policy that limits inline scripts allows the rules with `'inline-speculation-rules'` in its
`script-src`.

## A page that waits on the platform

A page is sent at once. What it shows that waits on the platform (a report, a chart, a count) is a region that asks for
itself once the page is shown, saying so until it's answered: an `HxRegion` with what it says meanwhile, its fragment
sending the operation ([Fragments](#fragments)):

<!-- snippet: web-waits -->
```razor
@page "/{tenant}/activity"

<main class="mx-auto flex max-w-2xl flex-col gap-4 p-4">
    <h1 class="font-heading text-2xl font-semibold">Activity</h1>
    @* The page is sent at once; what waits on the platform asks for itself once it's shown, and says so until it's answered. *@
    <HxRegion Get="@NoteActivity.For(Tenant)" class="rounded-card bg-card p-4 text-card-foreground">
        <p class="text-muted-foreground">Counting notes...</p>
    </HxRegion>
</main>

@code {
    [Parameter] public string Tenant { get; set; } = "";
}
```
<!-- end-snippet -->

Blazor's streaming rendering (`[StreamRendering]`) is refused in a web
([LEVEE025](rules.md#levee025-a-web-renders-on-the-server-statically)): the page it sends holds what it rendered
before its first await, and the rest comes after `</html>` as an update only Blazor's script applies, which a Levee web
doesn't load, so the page would show its placeholder for good, and so would a boosted navigation to it. A fragment
(a `[Fragment]`, `LeveeResults.Fragment<T>()`, `Fragments.RenderAsync<T>()`) is always rendered whole, whatever it awaits
([the decision](decisions/web-stream-rendering.md)).

## Live pages

A page follows a subscription over one stream, opened as the page's caller. Each time the subscription says something
changed, the stream renders the fragment a region shows, on the server, as the page's caller, and pushes it; the region
morphs it in, with no fetch of its own.

Start from what `dotnet levee generate live` writes, the whole of it in one web, building clean and tested:

```sh
dotnet levee generate operation notes.watch WatchNotes --subscription --result NoteView --scoped-by Tenant --access member --summary "..."
dotnet levee generate operation notes.list ListNotes --result "IReadOnlyList<NoteView>" --scoped-by Tenant --access member --summary "..."
dotnet levee generate live Notes --from WatchNotes          # --web Site when the app has more than one
```

- **The list,** `NotesList` (`Fragment<IReadOnlyList<NoteView>>` at `/notes/{tenant}/list`), loading the list operation
  that takes what the subscription takes, each item's members shown plainly to restyle. None is refused with the
  command that writes it: the page's first paint and every push load the same read, as the page's caller, so the list
  is an operation of its own rather than the subscription's opening read, which would open a stream per render.
- **The stream,** `NotesLive` (its `SseEvent`, `Changed`, and `MapNotesLive()`, mapped in `Program.cs` before the
  pages): `/notes/{tenant}/stream`, pushing the list on each change, as below.
- **The page,** `/notes/{tenant}`: the list its first paint, rendered with the page by an `<HxRegion Push Rendered>`
  inside the page's `<HxLive>`.
- **A test** in the app's browser tests (`tests/<Name>.BrowserTests`, made if the app has none): the page renders the list; its stream, opened as the page wrote it, sends nothing when
  nothing changed, pushes the list again for a change the stubbed platform streams, and for a write between the page's
  render and the stream's opening.
  Its fixtures are each item as the platform writes it, a value for every member the contract language allows (a
  nullable one too, a list one item, a nested record, a choice's first case, a value object's primitive); a member it
  can't make one of (a value object held to a pattern, a type Contracts doesn't declare) is a method the fixture calls,
  named for the member and throwing until it's written, which the command's output names.

The subscription's positional members are the page's route (text, a `Guid`, an `int`, a `long`); one that takes more
(a filter) is refused, a page written by hand that follows a signal instead (below). The handlers are left to write:
the subscription's watch, read, follow ([Subscriptions](subscriptions.md)) and the list's read; a write that signals
what the subscription watches is what makes the page change. The endpoint it maps, as the docs' web writes it:

<!-- snippet: web-live -->
```csharp
// One stream per page, as its caller: each change renders the list as the page's caller and pushes it.
app.MapGet("/{tenant}/notes/live", (string tenant, LeveeClient platform) =>
    platform.Live(new WatchNotes(tenant), LiveEvent.Push(NoteEvents.Changed, NoteList.For(tenant))));
```
<!-- end-snippet -->

The page opens it once, `<HxLive Stream="...">`, and a region inside follows its event,
`<HxRegion Get="@NoteList.For(Tenant)" Push="@NoteEvents.Changed" Rendered="true" />`, as [the page above](#you-write)
does: its first paint is the list, rendered with the page, and the stream pushes the list again when notes change.

- **Current from the moment it opens.** What the subscription yields as it opens (its handler's read of what is, before
  it follows its signals) is skipped, up to where the platform says it follows
  ([`following`](subscriptions.md#over-http)); a handler that watches no signals is following from its first item. The
  page's first paint says on the stream's URL what each pushed region's fragment loaded (`levee-seen`, a digest of its
  data, written by `<HxLive>` once the region's fragment has loaded), and once the subscription follows, the stream
  renders each pushed fragment and sends it only if its data isn't what the page showed: a write that committed after
  the page rendered and before the stream opened is shown, and nothing is sent when nothing did. It costs one render of
  the fragment per open, as the page's caller. A pushed region with no content is filled by that same push, rather than
  fetched beside the stream, whose fetch could read what's older than the stream's opening; a region that follows a
  signal is signalled once, as it fetches what the stream can't render
  ([the decision](decisions/web-fragments-pushed-over-the-stream.md)).
- **A burst is one push.** Changes that come within `LeveeWebOptions.LiveCoalesce` (20 ms) of the first are sent once:
  one render, one swap, however many notes a write touched.
- **Push, or fetch again.** A region's fragment is pushed when its URL is the page's for as long as the page is open (its
  route's values, the page's own). One whose fragment depends on what the reader changes after the page loaded (a filter,
  a page of results) follows a signal instead, `LiveEvent.Changed(NoteEvents.Changed)` and
  `<HxRegion ... Live="@NoteEvents.Changed">`, and fetches itself again with its own URL: a round trip more per change.
  Both are rendered as the page's caller, and cost the server one render per open page per change.
- **HTML made as it goes** (a reply as it's written) is `LiveEvent.Html(event, html)`, rendered with
  `Fragments.RenderAsync<T>()` from each item, `client.Live(subscription, item => ...)`, and added to the end of an
  `<HxFeed Html="@event">`. Every item is sent, those it opens with too: the feed shows only what the stream sends.
- **One stream per page,** which every live element on it shares; a page that opens more is said in the console in
  development.
- **Opening as the web stops,** it's answered `503`, as the platform answers a stream opening as it stops, and the
  browser opens it again.
- **Ended for a reason that may pass** (the platform out of reach), the browser opens it again after
  `LeveeWebOptions.LiveRetry`, and the page is brought up to date once it follows, since what changed meanwhile isn't
  known: a push, or a signal.
- **A resumable subscription resumes** ([Resuming a stream](subscriptions.md#resuming-a-stream)): the runtime says it reads
  runs (`levee-resumes` on the stream's URL), and the stream sends what it sends up to each position as one `levee/run`
  event carrying the position, which the runtime unpacks into the events it holds, so the browser has all of a run or
  none. Opened again (the browser's own reconnect, or htmx's with the position on its URL as `levee-after`), it goes on
  from there: a feed adds only what came since, and a pushed region isn't rendered again for it; a region that fetches
  itself is signalled once. A position that doesn't hold is a reset: pushed regions are rendered as they are now, and a
  feed's page loads again (`levee/reset`), since what it added can't be told apart. A run held for its position past
  256 KB of HTML is sent with none, and a reconnect then reads whole. Every Web replica runs 0.18 before a page resumes:
  one from before sends the whole feed again, as it always has.
- **Ended for good** (the caller signed out or lost access, at a recheck), its last event is `levee:closed` with the
  problem: the browser closes it rather than open it again, and `<levee-failure>` shows why. Refused as it's opened again
  (access lost while it was closed), it's told the same way. A push whose fragment is
  refused ends it the same way, but for `store.stale` (a write committed under its render), which is rendered again while
  the push is in hand, since an item's push has no catch-up to make it later; stale three times running, the stream ends
  to be opened again rather than for good ([the decision](decisions/a-read-on-one-snapshot.md)). The platform rechecks an open stream as it does any other
  ([Subscriptions](subscriptions.md#opening-and-rechecking)).
- **Done** (the subscription's handler ended its stream): what changed before is sent, then `levee/completed`, and the
  browser closes the stream with nothing shown, rather than open it again. A recheck the browser hasn't answered yet
  outranks it: the stream ends to be opened again, and checked as it opens
  ([the decision](decisions/a-live-page-whose-subscription-is-done.md)).
- **Held to the browser's caller, not only its credential.** The stream keeps the credential it opened with, which the
  platform rechecks; the browser's sign-in can change under it (signed out, or another member signed in in another tab),
  which only the browser's next request carries. So `<HxLive>` says on the stream's URL whom the page was rendered for
  (`levee-caller`, a digest of who their claims say they are), the stream won't open as anyone else, and every
  `LeveeWebOptions.LiveRecheck` (30 s, the platform's own interval) it asks the browser who's signed in there now
  (`levee:recheck`, which the runtime answers at the web's `/live/recheck`, `o.Paths.LiveRecheck`, with its cookies). Someone else, or no one: its
  last event is `levee:closed`, `live.caller_changed`, nothing more is read or pushed for whoever it was, and the page
  loads again as whoever is signed in, or as no one. A browser that doesn't answer before the next recheck has its stream
  ended, to open again, which checks as it opens. A page rendered for no one is asked nothing: it shows what anyone may.
- **Pushed with a token that holds.** The stream keeps the session's access token it opened with, which nothing refreshes
  while it's open (the browser's next request does, and only that request can set the cookie). So under `AddLeveeSignIn`
  nothing is pushed once the token is due a refresh, as any other request would refresh it: the sign-in's `Recheck` after
  the session's last refresh, near the token's expiry, or the session's end, whichever comes first. A burst whose render
  crosses it sends none of it, whatever the render answered. The stream ends there, the browser opens it again, its
  request refreshes the session, and the page is brought up to date. A recheck the browser answers
  (`LeveeWebOptions.LiveRecheck`) says who is signed in, never which token is current: the same person answering, their
  cookie holding a token since refreshed, doesn't extend the stream past it. A stream opened while the provider can't be
  asked holds while its token does, as any request does: until that token's expiry, after which it isn't opened until
  the provider answers. A push its own `each`
  makes is held the same (a feed that also pushes is opened again with it, its opening items sent again); signals and
  HTML go on, carrying no token, until the token expires: the platform ends the stream then, the browser opens it again and
  its request refreshes the session, the page shown nothing
  ([the decision](decisions/a-live-stream-outlives-its-token.md)). A feed whose opening items shouldn't be added again each
  time (a chat) is a resumable subscription's. A session that ended is answered `levee:sign-in`
  as the stream opens or as its recheck finds it, and the browser signs in again and comes back to the page.
- **Kept open through proxies:** an idle stream sends a keep-alive every `LeveeWebOptions.LiveKeepAlive`.
- **A pushed list's rows have stable ids.** The morph matches what the push brings to what the page holds by `id`, then
  by position: a row inserted above, with no ids, is matched to the next row's place, and the button the reader focused
  becomes the new row's, the next Enter pressing it. So each row's id is its identity's, and each control in it is the
  row's and its own: `<li id="@($"notes-{item.Id}")">`, `<HxButton Post="..." id="@($"notes-{item.Id}-archive")">`. The
  components take an `id` as written, which the morph keeps the element by, focus and all; a component's attribute
  takes one expression, so the id is an interpolated string, never `notes-@item.Id`. `generate live`, `generate action`
  and `generate form` write each, from the row's `Id` (or the first member named for one), and their tests check a push
  keeps them.

**Held:** the stream opens and pushes as the page's caller, rechecked by the platform and by the browser
(`live.caller_changed`), never with a token due a refresh; the regions are wired by Levee.Web's components
([LEVEE035](rules.md#levee035-htmx-is-wired-by-leveewebs-components-to-typed-fragments)); a page opening a second stream
is said in the console in development. **You decide:** the subscription and the read a page shows, whether a region is
pushed or fetched again on a signal, and `LeveeWebOptions`' coalescing and rechecks.

### Actions on a live list's rows

A button on each row (archive it, mark it done, set its status) holds four things at once: the version the reader saw,
the post's answer, the change it signals, and the list the stream pushes after it. `dotnet levee generate action`
writes them as one shape, over a page `generate live` wrote:

```sh
dotnet levee generate action Archive --on Notes --operation ArchiveNote --confirm "Archive this note?"
dotnet levee generate action MarkDone --on Notes --operation MarkNote --set State=Done
```

- **The post fragment,** `Archive` (`Fragment<TResult>` at `/notes/{tenant}/{id:guid}/{version}/archive`), sending the
  operation as the page's caller. Its input is filled from the page's route (`Tenant`), the row (each member the row
  has by name: `Id`), each `--set` (an enum, a bool, a number, text or a `Guid` every row's button sends) or its
  default. The version its caller saw is the row's `Version`, whatever the operation names it: the member its
  `ExpectedVersion` reads (`uint IVersionedOperation.ExpectedVersion => Version;`, or a getter returning another
  member), the positional `uint ExpectedVersion` that implements it as it's declared, or, on an operation that isn't
  versioned, a member named `ExpectedVersion`. What none of them fills is refused, naming the member, with its `Fix:`
  (suggesting `--set` only for a member `--set` writes); so is a row value no URL carries, a versioned operation whose
  row has no `Version` of its type, and a `--set` of the version, which would be no reader's.
- **Its answer is the list read again,** `<NotesList Tenant="@Tenant" />`, as the page's caller: the button's region is
  the list's `<HxRegion>`, which it morphs. The stream pushes the same render when the write's signal comes, so the
  action's answer and the push agree, whichever lands first.
- **The button,** `<HxButton Post="@Archive.For(Tenant, item.Id, item.Version)" id="@($"notes-{item.Id}-archive")">`,
  at the end of each row of `NotesList`: its URL is the row's, so each push renders it with the version the row has now,
  and the next press sends that one; its id is the row's and its own, so focus on it stays on it as rows come and go.
- **A button carries no idempotency key:** pressed again after its answer was lost, a versioned action is a stale
  version, below; one that isn't versioned is done again.
- **A stale version** (`store.stale`: the note changed since the reader saw it) changes nothing, and is answered as the
  list read again with the row as it is now and why above it, 422, which htmx swaps where it was asked for: the fragment
  returns `Refuse("version", "...")` for it. **A refusal** (the platform's validation failure) is answered the same way
  with the platform's message, as `Http.Refuse` answers a form. Any other failure is the page's `<levee-failure>`.
- **A test** in the app's browser tests (`tests/<Name>.BrowserTests`, made if the app has none): the button sends the row's identity and version and is answered with the list read
  again, the change it makes is pushed with the button at the row's new version, a stale version answers the row as it
  is now, and a refusal what the platform said. Its `StubPlatform` refuses an operation (`Refuse(operation, error)`) and
  keeps what each was sent (`Inputs`).

A button whose operation takes what no row has (a filter, a text the reader types) is a form instead
([Failures and 422](#failures-and-422)), which `generate form` writes.

**Held:** `generate action` refuses an input member it can't fill from the route, the row or a `--set`, and a version no
row carries; a stale version is `store.stale`, changing nothing, answered with the row as it is. **You decide:** the
operation, each `--set`, the `--confirm` text, and the markup of the button.

## Failures and 422

A form is an `HxForm` posting to a fragment, and is answered in its own place. Refused by the web or by the platform,
it comes back as it was sent, 422, saying what's wrong. Start from what `dotnet levee generate form` writes, building
clean and tested:

```sh
dotnet levee generate form NewNote --operation CreateNote --on Notes   # --web Site when the app has more than one
```

- **The post fragment,** `NewNote` (`Fragment<TResult>` at the page's route and `/new-note`), sending the operation as
  the page's caller. Its input is the page's route (`Tenant`; its scope is never a field), each `--set`, and a field per
  member the reader types, by its type: text an input, a number one of `type="number"`, a date, a time or an instant
  their own (a `datetime-local` read as UTC), a `bool` a checkbox, an enum a select, a value object that parses text
  (`static bool TryParse(string? text, out T value)`, an `email` or `uri` `Format` its input's type) an input. A
  `Guid Id` is the form's own, hidden, fresh each time it's shown and kept across a 422, so a note sent again under
  another key is the operation's own conflict. A member with a default no field takes is left to it; any other member
  is refused, with its `Fix:`, and so is an operation held to a version, which a blank form has none of (a row's action
  sends one).
- **Each field read as text,** then as its member's type: one that doesn't read is refused beside it, with what was
  typed kept, before anything is sent.
- **The form,** `NewNoteForm` (an `HxForm`), each field named by the key the platform names its member by, so a
  refusal marks it: `Refused.For("text")` matches the handler's `text` or `Text`, and `$.text`, the path of an input
  the platform couldn't read. A refusal naming no field it shows is said above it.
- **Done,** it raises `NewNoteEvents.Sent`, an `HxEvent<NewNoteSent>` carrying what was sent (an enum or a value object
  as its text), and a toast, and answers the form fresh. An element listens with
  `this.on(document, 'new-note-sent', ...)`, typed by the build ([Events a response raises](#events-a-response-raises)).
- **On the page** `--on` names: after an existing page's heading, or a new page whose route carries the operation's
  scope (`/notes/{tenant}`). Without `--on` it's placed nowhere, and the command says what to put where.
- **A test** in the app's browser tests (`tests/<Name>.BrowserTests`, made if the app has none): a valid submit sends the operation, each field by its key, and raises the event; a
  refused one answers 422 with the error beside its field and what was typed kept; and each key the platform may refuse
  a member by marks its field.

What it writes is the shape below, which a form written by hand keeps:

<!-- snippet: web-form -->
```razor
@attribute [Fragment("/{tenant}/notes", Method = FragmentMethod.Post)]
@inherits Fragment<NoteView>
@inject LeveeClient Platform

@if (Refused is not null)
{
    <NoteForm Tenant="@Tenant" Id="@Id" Text="@Text" Refused="@Refused" />
}
else
{
    <NoteForm Tenant="@Tenant" />
}

@code {
    [Parameter] public string Tenant { get; set; } = "";

    // A post's other parameters are its form's fields, by name.
    [Parameter] public Guid Id { get; set; }

    [Parameter] public string? Text { get; set; }

    // Refused by the web or by the platform (a validation failure), the form comes back as it was sent, 422, each error by
    // its field; any other failure fails the render, as OrFail does.
    protected override async Task<Result<NoteView>> LoadAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(Text))
        {
            return Refuse("text", "Write something first.");
        }
        var created = await Platform.SendAsync(new CreateNote(Id, Tenant, Text), ct);
        if (created.IsSuccess)
        {
            Http.Response.Trigger(LeveeEvents.Toast, new ToastDetail("Saved."))
                .Trigger(NoteEvents.Saved, new NoteSaved(created.Value.Id, created.Value.Text, created.Value.CreatedAt));
            // The overview's chart counts what was just written: its region, wherever the page shows it, fetches itself again.
            Http.Response.RefreshRegion(NoteActivity.For(Tenant));
        }
        return created;
    }
}
```
<!-- end-snippet -->

<!-- snippet: web-form-markup -->
```razor
@* Posts to SaveNote, and is answered in its own place: the form again, refused or fresh. *@
<HxForm Post="@SaveNote.For(Tenant)" class="flex flex-col gap-2">
    @* The note's id, kept across a 422: sent again under another key, it conflicts rather than writes a second note. *@
    <input type="hidden" name="id" value="@Id" />
    <label for="note-text" class="text-sm font-medium">Note</label>
    <textarea id="note-text" name="text" aria-invalid="@(Error is null ? "false" : "true")" aria-describedby="note-text-error"
              class="rounded-control border border-input bg-background p-2">@Text</textarea>
    @if (Error is not null)
    {
        <p id="note-text-error" class="text-sm text-destructive">@Error</p>
    }
    <button type="submit" class="rounded-control bg-primary p-2 text-primary-foreground">Save</button>
</HxForm>

@code {
    [Parameter, EditorRequired] public string Tenant { get; set; } = "";

    [Parameter] public Guid Id { get; set; } = Guid.NewGuid();

    [Parameter] public string? Text { get; set; }

    [Parameter] public FormRefusal? Refused { get; set; }

    // The text's own error, or what the platform said of the whole when it named no field.
    private string? Error => Refused is null ? null : Refused.For("text") ?? Refused.Message;
}
```
<!-- end-snippet -->

- **The post fragment answers each case:** a success the form fresh; a refusal the form again, 422, its load's
  validation failure, the platform's (its `Fields` each error by the field's path) or the web's own
  (`return Refuse("text", "Write something first.")`), as `Refused`, a `FormRefusal` the form reads,
  `Refused.For("text")` beside its field; any other failure fails the render, as `.OrFail()` does,
  `LeveeResults.Failure(error)`. Refused, it has no `Data`, so its markup asks `Refused` first. A post fragment that
  sends nothing refuses the same way with `Http.Refuse("text", "...")` in `OnInitialized`, and `Http.Refuse(error)` takes
  a platform's failure. An endpoint of the app's own (a post from elsewhere) answers the same way with
  `LeveeResults.Answer(result, ok, invalid)` and `LeveeResults.Invalid<TForm>()`.
- **A failure, to htmx,** is the problem (`application/problem+json`) at its kind's status, which `<levee-failure>`
  shows with its trace. Signed out (a visitor posting a form whose operation needs a caller), the browser goes to the
  web's sign-in and back to the page, Development's or the identity provider's alike; a web with neither (a public
  site) reloads the page. Signed in and refused as no one (the session's token no longer holds), the page reloads, so
  the session's own sign-in refreshes or ends it; refused again within seconds of that reload, the platform refuses
  whatever the web forwards (it trusts another issuer, or another audience), so the failure is shown instead and logged
  with its `Fix:`, never reloaded without end. **To a whole page** it's the status alone, for the app's status pages
  (`UseStatusCodePagesWithReExecute`).
- **Focus follows the refusal:** `<levee-focus>` moves to the first field marked `aria-invalid="true"` in the form the
  answer brought, whose description is its error: the element htmx settled, never the form the swap took away. Focus
  already on a refused field stays there; anywhere else (the submit button htmx gave it back to, a field that wasn't
  refused) it moves.
- **A form sent twice is written once:** `HxForm` carries an idempotency key, fresh each time it's shown and kept
  across its own 422, and the post sends each write made signed in under it (a guest the post itself started included),
  with no code of the post fragment's:
  `Platform.SendAsync(op, ct)` takes it (a second write of the same operation in one post, the key numbered, `key/2`, in
  the order the post calls them; sends of one operation started from branches that each await first aren't ordered, so
  give those keys of their own). So the form sent again after its answer was lost (the network dropped, the reader
  pressed again) gets the first answer, within the platform's key lifetime; edited in between, it's
  `idempotency.mismatch` (what a key answers: [A typed client](clients.md#a-typed-client)). A visitor who isn't signed
  in has no key the platform holds, so their write goes with none and is sent once, never retried, and takes no number. The note's id is the
  form's too, so the same note sent under another key (the page loaded again) is the operation's own conflict. A
  transient failure is the `LeveeClient`'s to retry, under the same key ([A typed client](clients.md#a-typed-client)).

**Held:** a post's parameters are its form's fields
([LEVEE158](rules.md#levee158-a-post-fragments-parameters-are-its-forms-fields)), refused at start too; a post carries the
page's antiforgery token ([Antiforgery](#antiforgery)); a form's write made signed in (a guest its post started too) writes once
under its own key.
`generate form` refuses a member no field can take, and an operation held to a version. **You decide:** the fields, the
web's own refusals and their messages, and what a success raises.

## Signing in

The web holds its user's session, and the platform decides who they are. The web signs its user in (its own cookie,
over the app's identity provider) and keeps the access token the sign-in saved; `ForwardCredentials`, in the shared Web
project, sends it with each platform call as a bearer token (`await http.GetTokenAsync("access_token")`) when the
caller signed in, and nothing when they didn't, so what anyone may do goes through as no one, with or without an
identity provider configured. The Host authenticates the token and makes the principal (`Authentication.Principal`, a
`Member` of the token's `sub`, as the scaffold writes it, a member of the tenants their memberships name). No web decides who anyone is, and a browser never sends the
platform a credential of its own. [Sign-in](sign-in.md) has production's end to end, the provider an external one or
the app's own. The session's tokens are kept in the web's session store, and the browser holds a small credential cookie for
them ([In production](#in-production)).

Before the identity provider is wired, Development has a stand-in for both sides, which `generate web` and `new` write.
The mechanism is Levee's; what a caller is (a subject and a tenant, an org and a workspace, a subject alone) is the app's,
named in the web and read by the Host's own code ([the decision](decisions/web-development-sign-in.md)):

- **The web:** `AddAuthentication().AddLeveeDevelopmentSignIn(fields)` and `app.MapLeveeDevelopmentSignIn()`, at the
  web's `/sign-in` and `/sign-out` (`o.Paths` moves them). Its page is the web's own, `o.Pages.DevelopmentSignIn<DevelopmentSignIn>()`,
  in the web's layout: Levee gives it the fields, who's signed in, why the form came back, and each form's action and
  token ([below](#a-page-levees-sign-in-answers-with)). It asks for each field, no password, and signs you in with a cookie holding a Development token that
  carries them, which `ForwardCredentials` forwards as it would the provider's. Each field is a claim the Host reads,
  named as the identity provider's token names it: the scaffold's is `new DevelopmentSignInField("sub", "Subject", "ada")`
  (a name, a label, what the form holds before you type), the subject alone, since where a person belongs is their
  memberships, never a claim. A field left empty is
  left out; none at all is the page again, 422. A post to the web's sign-out signs out, back to its root. The cookie is named for the web
  and its checkout (`.Levee.DevelopmentSignIn.<ApplicationName>.<checkout>`): an app's webs all run on localhost in development, where a browser
  sends each the cookies the others set, so signing into one never signs you out of another
  ([Antiforgery](#antiforgery)).
- **The Host:** `AddAuthentication().AddLeveeDevelopment()` and `app.UseAuthentication()` before `MapLeveeOperations`:
  a Development token is the caller, each field a claim of its name. The delegate `MapLeveeOperations` takes makes the
  principal from the claims, the same delegate production's token goes through, so an app with another shape changes
  the web's fields and its `Authentication.Principal` together. An org's workspace, say, is
  `AddLeveeDevelopmentSignIn(new("sub", "Subject"), new("org", "Organization"), new("workspace", "Workspace"))` on
  the web and a principal made from the claims `sub`, `org` and `workspace` on the Host; an app with no tenants asks
  for `sub` alone.
- **Only in Development.** Each is registered behind `builder.Environment.IsDevelopment()`, and each refuses to start
  anywhere else ([startup checks](reference/startup-checks.md#security)): the token is unsigned, whoever a request says it
  is. Outside Development the same places hold the app's own ([In production](#in-production)).
- **A caller with no web** (curl, an MCP client, a test over HTTP) sends a Development token itself, as
  `Authorization: Bearer <token>`: `dotnet levee token sub=ada` prints one carrying those claims, in order,
  the first who signed in, and a test makes one with `Levee.Testing`'s `LeveeDevelopmentToken`. It's the token a web's
  sign-in makes, honored by the Host's `AddLeveeDevelopment()` alone, so only in Development:

<!-- snippet: development-token -->
```csharp
using var http = host.GetTestClient();
// Signed in as a web's Development sign-in signs in: each value a claim the Host's principal is made from.
http.DefaultRequestHeaders.Authorization = new("Bearer", LeveeDevelopmentToken.For(("sub", "ada")));
```
<!-- end-snippet -->

```shell
curl -X POST -H "Authorization: Bearer $(dotnet levee token sub=ada)" http://localhost:5100/ops/health.ping
```

**Held:** Development's sign-in, on the web or the Host, refuses to start anywhere but Development
([startup checks](reference/startup-checks.md#security)): its token is unsigned. A principal is made only where the app
composes ([LEVEE021](rules.md#levee021-who-an-operation-runs-as-is-decided-where-the-app-composes)), by the same delegate
production's token goes through. **You decide:** the fields a web asks for, each a claim named as the identity
provider's token names it, and the principal the Host makes from them.

### In production

Outside Development the same places hold the app's own: the web's `AddLeveeSignIn` (the same
`ForwardCredentials` forwarding its access token) and, for an external provider, the Host's `JwtBearer` validating it,
with `MapInboundClaims = false` so its claims keep the names the mapping reads (`Microsoft.AspNetCore.Authentication.JwtBearer`,
ASP.NET Core's own):

<!-- snippet: web-sign-in -->
```csharp
// The session is the web's: its cookie over the identity provider (Identity:Authority, ClientId, ClientSecret), its access
// token refreshed as it goes on and revoked as it signs out, which ForwardAccessToken sends.
builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration);
```
<!-- end-snippet -->

<!-- snippet: host-sign-in -->
```csharp
// The access token a web's sign-in saved and forwards, validated against the identity provider; its claims keep their names.
builder.Services.AddAuthentication().AddJwtBearer(options =>
{
    options.Authority = builder.Configuration["Identity:Authority"];
    options.Audience = builder.Configuration["Identity:Audience"];
    options.MapInboundClaims = false;
});
```
<!-- end-snippet -->

- **The session's tokens are Levee.Web's to keep.** `AddLeveeSignIn` composes its cookie over OpenID Connect (the code
  flow with PKCE, `offline_access`, the tokens saved, `Identity:Authority`, `Identity:ClientId` and
  `Identity:ClientSecret`), answering the provider at `/signin-oidc` and `/signout-callback-oidc`, the two addresses the
  Tool registers the web with (`LeveeIdentitySetup.WebClientAsync(owner, id, secret, <web>/signin-oidc,
  <web>/signout-callback-oidc, ct)`). Every hop of a sign-in is a redirect the browser follows: the provider answers with
  the code in the address (single use, bound to the challenge by PKCE), never a page of its own that posts itself
  ([the decision](decisions/every-sign-in-hop-a-redirect.md)). The provider's address is https, or the web's first sign-in is refused; in Development alone it
  may be http, as `dotnet levee dev` serves the Host, with no code of the app's, and the sign-in's correlation cookies are
  `SameSite=Lax` there, which a browser keeps from `http://localhost`. Under `dev` the web's `Identity:Authority`
  is the Host's URL as `dev` serves it (`http://localhost:<port>`), set for it where the Host references Levee.Identity.Host;
  a web run alone names it, at `localhost`, the host name the provider issues its tokens as, never `127.0.0.1`. `MapLeveeSignIn` maps
  a post to the web's `/sign-out` (`o.Paths.SignOut`), its antiforgery token checked: the refresh token revoked at the provider (the session's every
  token with it), the session's tokens cleared from its record (the record and its cookie kept, the browser no one from then), the provider's own session ended without asking again, and the browser back at the
  `returnUrl` it posted (a path of the web's own); a guest's goes straight back, since none holds a sign-in in the browser at
  the provider. A `GET` there is the web's sign-out page, whose form posts it, for a link to reach; reached without the
  browser's antiforgery cookie (a link from another site), it takes one same-site step first (a refresh with nothing to
  read), so the cookie the browser holds is never replaced by a new one, and a step that didn't hold is the page offering it
  as a link. A sign-in that doesn't finish at `/signin-oidc` (the provider refused it,
  or the browser came back without the state it left with) is the web's sign-in-failed page, linking to start again from
  where it began: an app's own start from its page (the page a GET asked from, else the page of the web's whose form
  sent it), so the person passes through what the app asks there again; Levee's sign-in, and one a session's end
  started, as a sign-in at the web's sign-in path; a guest's as a guest's. It has the
  request's trace id, logged at Warning: 400 for a refusal, 502 where
  the provider was out of reach, failed or answered what can't be read
  ([the decision](decisions/a-provider-error-at-a-webs-callback.md), and
  [an app's start](decisions/a-sign-in-tried-again-from-where-the-app-began-it.md)). An app's own replaces
  `OnRemoteFailure` after `AddLeveeSignIn`.
- **The session is kept behind a credential.** Its ticket, access token and refresh token live in the web's session
  store, which every replica shares; the browser holds a credential cookie per session (`.Levee.Session.<app>.<label>`, in Development `.Levee.Session.<app>.<checkout>.<label>`),
  written once as the session begins and never again. Every update to the session (a renewal, a sign-out, the end of a
  session whose refresh was refused, a sign-in over it) is a write conditional on the session the request read, so a
  response the browser receives late, whatever it was for, neither puts back an older session nor takes a later one away:
  a second tab's sign-out of a guest already signed out, arriving after the browser started the next guest, ends nothing
  of it ([the decision](decisions/a-webs-session-kept-behind-a-credential.md)). A sign-in's callback writes only over the
  session its challenge began from: one that comes back to a browser holding another session since (another tab's sign-in,
  a sign-out, another guest) writes nothing, and its page offers to try again. A sign-in's answer the browser receives late
  takes nothing from what it did since: a sign-in from a session that moved on takes over the session it moved to only
  while the browser has never presented that one (its own record decides, the browser's first request with it marking it),
  and begins after it, so the late answer is the older credential, retired; once presented, it's the browser's and the
  stale sign-in writes nothing. A credential's cookie is the web's by its exact name, its prefix and a twelve-character
  label, so a web whose name extends another's on the same path (`Acme.Admin` beside `Acme`) never opens or deletes the
  other's. A sign-out ends what the session's record holds as it's written, read again whenever another write came first
  (a sign-in's callback marking it, or moving it on), so a sign-in begun before it never writes after it. Sent while the
  browser presents a session that moved on, it ends what it moved to and the browser hasn't presented, racing that one's
  first presentation on its own record, so a sign-in's answer delivered after the sign-out signs no one in. A sign-in's
  callback that loses to it writes nothing, and revokes nothing: the person's provider sign-in may be another client's too. Over Levee.Identity's store a sign-out's own write ends the provider's sign-in of the ticket it
  clears: every token of it is refused from then, a rotation the web never received included. A sign-out revokes the
  refresh token of the ticket it cleared, so a refresh its own request made first is the one revoked, asked again by every
  replica until the provider acknowledges it, and the token a refresh still on its way as the browser signed out was
  answered is kept with the sign-out's own before it's revoked, so a provider that doesn't answer leaves it to every
  replica's worker; the provider's
  own front-channel sign-out of a person (`/signout-oidc`) signs the browser out, no one from then, never sent to sign in
  again. A session 0.14 kept whole in its cookie is no one's: the cookie is deleted at its first request and the person
  signs in again. A web over Levee.Identity keeps its sessions
  there, with nothing configured: each request presenting a credential reads its session from the Host's provider (one
  call, the web's client authenticated), and a provider that can't be asked refuses that request 503 `session.unavailable`,
  the credential kept, even a page that calls the platform for nothing. A web over another provider registers its own store
  ([A session store of the web's own](#a-session-store-of-the-webs-own)).
- **Refreshed as it goes on, once.** A request refreshes the session's access token past `Recheck` (five minutes) or near
  its expiry: the last quarter of its lifetime, at most its last minute (a fifteen-minute token in its last minute, a
  one-minute token in its last fifteen seconds), so a long session outlives its first token and ends within `Recheck` of
  the provider ending it. Requests on a replica refreshing the session at once share one refresh, published to the store
  over the generation it refreshed; every request after reads it with the cookie it already had. Levee.Identity answers a
  session's refresh token presented again alike (another replica at the same instant, an answer the web never received),
  in the session's turn, so no web needs sticky sessions and no late request replays a spent token; one presented two
  refreshes behind is answered that the session moved on, which ends nothing. Over another provider, one replica at a
  time sends a refresh token, claimed in the store, and one whose answer may have been lost is never sent again: the
  session holds while its access token does, then ends. The shared refresh claims, asks and publishes on its own (the
  provider asked for no more than eight seconds, the claim held through the publishing, a minute at most), so a request
  that stops waiting (a tab closed) loses nothing the provider answered; a refusal is kept with the session, and the next request on it is answered
  as ended. A refresh the provider can't answer (out of reach, failing, asking to be asked again, as it does while a
  guest's move is under way, or refusing the web's own credentials, `invalid_client`, as a secret rolled on one replica
  first is, logged at Error) holds the session while its access token does; past that token's expiry the request is
  refused 503 `session.unavailable` (a page of the web's own; htmx the problem; a live page's recheck an empty 503) and
  the cookie kept, never cleared, so the next request asks again, until the session's own end. The web's sign-in (its
  GET) goes on as no one meanwhile, so a sign-in carrying a guest's merge still to be settled starts from it, and the
  page offers it: "Finish signing in", back to the page. The app's own sign-in page, where it names one, renders as no
  one too (its GET; a post to it, or a step beneath it, is refused 503 as the rest are, but on a web with no provider
  sign-in while the browser holds a guest's move still to be answered: below). A refresh
  the provider refuses ends the session, and so do a session past its own end and one that holds no access token: that request,
  and any sent with the same cookie in the thirty seconds after (another tab's at once), is answered before anything of
  the app's runs, the browser sent to sign in again and back to the page it was on, as the page's own request is. A page
  is sent there itself; htmx is answered 401 `unauthenticated` with `HX-Redirect` to the web's sign-in,
  `/sign-in?returnUrl=<the page>` (`o.Paths.SignIn`, which `MapLeveeSignIn` maps: the provider's sign-in, then back,
  `&loginHint=<address>` telling the provider who's expected, as an invitation's link does); a
  live page's stream is answered `levee:sign-in`, and its recheck 401 saying where, on whichever replica it lands;
  anything else is 401. A web that signs people in from its own page names it, and each of those goes there instead
  (the app's own sign-in page, below). A fragment is never sent on to the platform as no one, nor its page reloaded as no one.
- **A session that's over is no one, its cookie kept.** Neither an end nor a sign-out deletes the credential cookie: the
  session it names stays in the store, ended, so the browser's next sign-in is ordered after it, and a sign-in's answer
  arriving late writes nothing over it (a credential cookie no key ring opens is the one deleted, answered as ended). Past
  those thirty seconds, from the next request after a sign-out in another tab or the provider's own sign-out, and once its
  record is gone (swept a day past its end), the request runs as no one: the app sees an anonymous caller, as before
  anyone signed in. A page renders for anyone; one that requires sign-in (`[Authorize]`, `RequireAuthorization()`)
  challenges, the provider's sign-in and back to it; an operation is refused as it is for anyone who never signed in (one
  that needs its caller 401 `unauthenticated`, which sends htmx to the web's sign-in and back; one the app's policy
  refuses no one, as the policy answers, and htmx goes to the app's own sign-in page where it names one); and an app's
  page offers its sign-in as it does to anyone (`o.Paths.SignIn`).
- **Every path is the app's, and so is every page.** Levee's defaults are plain paths of the web's, never a Levee-branded
  one, each the app's to move where the web composes, `AddLeveeWeb(o => o.Paths.SignIn = "/login")`, under its path base:
  the sign-in at `/sign-in`, its sign-out at `/sign-out`, its same-site step at `/sign-in/continue`, a guest's start at
  `/guest`, a live page's recheck at `/live/recheck` and its built assets at `/dist` (Vite's at `/_vite` in Development).
  Each mapping refuses to start with one that isn't a literal path of the web's own (a query, a route template, a dot
  segment, a trailing slash, the root) or one another answers already (another of them, the provider's callbacks), and the
  web refuses to start where an endpoint of the app's own is mapped at one of them, its route the same literal path on a
  method both take (a `GET /sign-in` of its own beside `MapLeveeSignIn()`, a route at its OpenID Connect callback, one
  beneath the assets' prefix), saying where to move it ([startup checks](reference/startup-checks.md#webs)); a route of the
  app's with a parameter, a constraint or a catch-all, or one held to a host, is left to routing.
  A sign-in registered and never mapped is refused at start too. A person signed in goes straight back to its `returnUrl`; a guest signs in from it, carrying
  what it made. A `returnUrl` is the browser's address, the path base with it: one that isn't a root-relative path of the
  web's own (another host, `//`, `/\`, `~/`, a control character, a dot segment, a path outside the web's path base) is the
  web's root, never refused: it's the caller's input, and a link carrying a bad one still signs in. Under a path base the
  base is compared as the proxy forwarded it, by case (`/App/orders` isn't beneath `/app`), and the address goes on written
  from what it decodes to
  ([the decision](decisions/a-return-address-the-browser-reads-as-local.md)). A page another header names (a form's
  `Referer`, htmx's `HX-Current-URL`) is held to the path base the same way. An app's own route may still challenge
  itself (`Results.Challenge(...)`) ([the decision](decisions/an-apps-routes-are-its-own.md)).

- **A guest is made on the web's server.** The first time a visitor does something that needs a caller (the funnel's first
  answer), the endpoint calls `await HttpContext.SignInAsGuestAsync(ct)`: the web asks the provider for a guest with its own
  client credentials, the browser sent to no page of the provider's, signs the browser in with its cookie, and this same
  request's platform calls already carry the guest's token, the page's next post the antiforgery token of who it is now. Browsing makes no guest.
  Someone signed in already stays who they are. Too many guests from the visitor's address is `guest.too_many` (429, its
  wait), a refusal `guest.refused`, the provider out of reach `guest.unavailable`: an answer the app shows, never an
  exception. The form that starts it carries a key, fresh as its page renders: `<GuestKey />` inside a plain form, beside
  `<AntiforgeryToken />` (an `HxForm` carries one already, and a `<GuestKey />` inside it writes none). The guest is the browser's, claimed under its antiforgery cookie
  (whose token the start checks itself): every form the browser sends at once converges on one guest, the second answered
  `guest.unavailable` before any writes and its retry that guest; a form sent again after its answer was lost is that guest
  again, its credential written again and its session validated (refreshed if due) as any is, never a second guest; one
  sent before the browser had the guest's cookie is told to try again, and a page rendered after the browser lost that
  cookie begins a new one. The key is the first write's: the endpoint sends it under the same key (`GuestKey.Field`), so
  that write is made once too. A start with no key, one that isn't a form's own, or no antiforgery cookie to tie it to, is
  refused 400 `guest.key_missing`, logged at Error with the fix. A browser holding a session that isn't live (it signed out,
  its session ended, a sign-in's answer is still on its way) is answered with a credential reserved for its guest, one
  per browser so every form it sends goes on into the same one, and the form sent again makes the guest in it, so its
  first write is under a credential the browser held before it, and no answer lost or late on the way can take it. The
  browser sends it again itself: answered through `LeveeResults.Failure` or a fragment's failure, that answer is a `307`
  to the address it posted to (`levee_reserved=1` added to its query), which a plain form, `fetch` and htmx follow with the
  same method and body, its token and key, so one action makes the guest. That try is never sent round again: one that
  still presents no reservation (a client that kept no reservation's cookie) is answered `guest.unavailable`, as are one
  sent before a sign-out that retired the reservation it carried, beside the session it was reserved from (the reservation
  alone, a form with no session, starts a guest as any such form does), and the first where the app answers the failure
  itself.
  Sent again once someone signed in meanwhile (another tab), its form's token names its visitor, never them, and it's
  refused (`antiforgery.invalid`). A proxy in front of the web passes `levee_reserved` through, as any query
  ([Deploying](deploying.md#every-replica)). The whole post runs twice, so an endpoint does nothing before the start it
  wouldn't do again. A fragment's failure keeps the cookies its response already carried, as an endpoint's does, but an
  antiforgery cookie minted for the form it was rendering, and isn't stored. A sign-out that presents the session but not
  the reservation (sent before the browser held it), landing between the guest's move into the reservation and its first
  write there, leaves that guest signed in: the browser's next request is that guest, and signing out again ends it. A
  person's sign-in begun with no session takes the browser's guest claim before its callback writes, so a
  first guest made meanwhile keeps the browser; one a first form made and never got the answer of is given back as the
  sign-in begins, and carried. A sign-in begun by a link from another site, which never carries the browser's Strict
  antiforgery cookie, takes one step of the web's own first (`/sign-in/continue`, its challenge protected in the
  address, the app's handler not run again; past its minute, a sign-in from the start, with no page to go back to, since
  only the app's own start could ask again what it asked), where the cookie is read; a browser with none is given its
  first. Signing in carries the guest's work to the person, merged server-to-server, at the sign-in's last step, before
  their cookie is written: the one way a guest's work moves ([Sign-in](sign-in.md#guests), [the
  decision](decisions/a-guest-moved-only-by-its-webs-sign-in.md)), and a sign-in begun before the guest was made, coming
  back after, writes nothing over it: its try carries the guest. Every replica of the web runs this release, as the Host
  does, before the web makes a guest: an earlier one's callback writes the person's cookie with no merge. Such a guest has
  no way back, and its sign-out ends nothing at the provider:

<!-- snippet: web-guest -->
```csharp
// The funnel's first answer: the visitor becomes a guest here, server-to-server, never via the provider's pages, and this same
// request's call already carries the guest's token. Browsing before it made nothing.
app.MapPost("/try", async ([FromForm(Name = GuestKey.Field)] Guid key, HttpContext http, LeveeClient platform, CancellationToken ct) =>
{
    if (await http.SignInAsGuestAsync(ct) is { IsSuccess: false } refused)
    {
        return LeveeResults.Failure(refused.Error!);
    }
    // A guest's partition is its own subject.
    var partition = http.User.FindFirstValue("sub")!;
    // The form's key is the note's id and its write's key: the form sent again after its answer was lost writes it once.
    return LeveeResults.Answer(await platform.SendAsync(new CreateNote(key, partition, "My first note"), key.ToString(), ct),
        _ => Results.LocalRedirect($"~/{partition}/notes"));
});
```
<!-- end-snippet -->

- **Or a guest is started through the provider.** `MapLeveeSignIn` maps `GET /guest?returnUrl=/<your-path>`
  (`o.Paths.Guest`): the provider makes a guest with no page ([Sign-in](sign-in.md#guests)), the web's session holds
  it as one made on its server, and the browser comes back to the path. A `returnUrl` that isn't a path of the web's own is
  its root, `/`, as at the sign-in path; someone already signed in stays who they are, a browser whose guest claim holds a guest
  already is that guest, and one entering from another site takes the sign-in's same-site step first. An endpoint of the app's own returns
  `LeveeSignIn.SignInAsGuest(returnUrl)`: it's a challenge, which owns the response, so it's the endpoint's result, never
  awaited ahead of a result of the endpoint's own. A guest has no link back to itself: its web's session is all that holds it.
- **A person signs in from the web's own pages, server to server.** A web registered first-party
  (`WebClientAsync(..., firstParty: true, ct)`) collects an address and the code sent to it in its own pages, and the
  provider's are never visited: `await http.SendSignInCodeAsync(address, ct)` sends the code (`SignInCodeSent`: the address
  as sign-in keeps it, when the code expires, the flow), `await http.VerifySignInCodeAsync(code, flow, ct)` checks it and
  answers an `AddressProof` (the address proved, and nothing else: no account made, no one signed in, so it verifies a
  phone with no account ever existing; a wrong guess at a live code counts towards the lockout of the account holding the
  address, which the provider reads for it), and `await http.SignInWithProofAsync(proof, ct)` redeems it once: the account
  holding the address found or made, the app's sign-in decision asked, the browser's guest merged as the sign-in callback
  merges it, and the web's session written, this same request's platform calls the person's. `SignInWithCodeAsync(code)` is
  the last two at once. An `AddressProof` is a plain record a web may keep server-side between its pages (a phone verified
  in onboarding, signed in with later): what signs in is the provider's challenge its token names, never its `Address`; an app
  reading `Address` reads what it kept, so it keeps it where only it writes. Each is a post of the web's own page (its antiforgery token held) and answers a `Result`, never an
  exception: `sign_in.address_invalid`, `sign_in.elsewhere` (the address signs in at its provider: send the browser to
  `/sign-in`, or, on a web with `o.Paths.SignIn = null`, challenge the provider, `Results.Challenge(new() { RedirectUri =
  back }, [OpenIdConnectDefaults.AuthenticationScheme])`, `back` the page's way back, held to the web's own), `sign_in.code_wrong`, `sign_in.code_expired`, `sign_in.too_many` (429), `sign_in.verification_invalid`,
  `sign_in.refused`, `sign_in.signed_in`, `sign_in.session_changed` (send a new code from where the browser is now),
  `sign_in.guest_moved`, `sign_in.guest_refused`, `sign_in.unavailable`. The flow is the browser's, a protected cookie of the
  web's per flow, holding the session the browser had as the code was sent: verified and redeemed only there, and redeemed
  only while that session holds. Every replica of the web shares one key ring: a record it can't open is taken as retired,
  so a replica on a ring of its own can sign in over a session whose record it can't read
  ([Every replica](deploying.md#every-replica)). A
  first-party session signs out with the web's sign-out, ended server-to-server and recorded as the person's sign-out, and
  the browser goes straight back ([Sign-in](sign-in.md#first-party-sign-in-server-to-server)):

<!-- snippet: web-first-party-sign-in -->
```csharp
// The funnel's own sign-in, server to server: the phone its page collected gets a code, and the code its page collected signs
// the person in (the account found or made, the guest's notes merged into it, the session written), never via the provider's pages.
// The code's page names its flow, so a second tab sending another code never answers for this one.
app.MapPost("/start/phone", async ([FromForm] string phone, HttpContext http, CancellationToken ct) =>
    await http.SendSignInCodeAsync(phone, ct) switch
    {
        { IsSuccess: false } refused => LeveeResults.Failure(refused.Error!),
        var sent => Results.LocalRedirect($"~/start/code?flow={Uri.EscapeDataString(sent.Value.Flow)}"),
    });
app.MapPost("/start/code", async ([FromForm] string code, [FromForm] string? flow, HttpContext http, CancellationToken ct) =>
    await http.SignInWithCodeAsync(code, flow, ct) is { IsSuccess: false } refused
        ? LeveeResults.Failure(refused.Error!)
        : Results.LocalRedirect("~/welcome"));
```
<!-- end-snippet -->

- **The app's own sign-in page.** A web that signs people in from its own page
  names it, `o.Paths.SignInAgain` (null unless named), and Levee sends a browser whose session ended there rather than to
  the provider, `?returnUrl=` the page it was on (its path base and query with it): a page by a redirect, htmx by
  `HX-Redirect`, a live page by `levee:sign-in` and its recheck's header, and an htmx request the platform refuses as no
  one. Levee's sign-in stays mapped at `o.Paths.SignIn`, and the page links to it for what only the provider's pages do (a
  passkey, an external login): a plain link, never boosted, to the path base and `o.Paths.SignIn` with `?returnUrl=` the
  address it was given. For thirty seconds after a session ends,
  the browser's cookie is read as ended, so nothing it sends runs as no one: except the page and every path beneath it, any
  method (its steps, laid out as the app's are: `/log-in/verify` is the page's, `/log-in-x` isn't), and Levee's sign-in,
  guest start and same-site step as a link reaches them, each of which answers as for anyone. A fragment or live region of
  the page or a step beneath it refused as no one leaves the browser where it is, and where it goes back to with it, rather
  than sending it to the page again. A guest's work moves with the
  sign-in from the page, first-party or through the link, as from any: a guest still signed in is that guest there, and
  a guest whose session ended with a sign-in carrying it still to be answered is carried by the next one. Signed in, the
  page sends the person on through the same address, which, for someone signed in, goes straight back to the address
  held to the web's own (another app's path on the same host is the web's root). `MapLeveeSignIn` refuses to start where
  it isn't a literal path of the web's own, or where it's one of Levee's paths or the provider's callbacks
  ([the decision](decisions/the-apps-own-page-signs-in-again.md)). Unchanged: a page that requires sign-in
  (`[Authorize]`) challenges the provider, ASP.NET's default challenge; an app sending it elsewhere names its own. What
  sends a browser to the page is a session Levee finds ended as the browser uses it (its refresh refused, or ended
  elsewhere). The web's own `HttpContext.SignOutAsync` sends it nowhere: the session ends and the next request is no one,
  but what this one answers is the app's; `LeveeSignIn.SignOut(returnUrl)`, below, is the sign-out that redirects.

<!-- snippet: web-sign-in-again -->
```csharp
// A browser whose session ended goes to the app's own page, ?returnUrl= the page it was on, never the provider's.
builder.Services.AddLeveeWeb(o => o.Paths.SignInAgain = "/log-in");
var app = builder.Build();
// The page itself, at each step: where to go back to, and once a code is sent its flow, carried in the address.
app.MapGet("/log-in", (string? returnUrl, string? flow) => new RazorComponentResult<Components.LogIn>(new { ReturnUrl = returnUrl, Flow = flow }));
// The phone number posts to the page itself, the code to a step beneath it: both are the page's while a session ends.
app.MapPost("/log-in", async ([FromForm] string? phone, [FromForm] string? returnUrl, HttpContext http, CancellationToken ct) =>
    await http.SendSignInCodeAsync(phone ?? "", ct) switch
    {
        { IsSuccess: false } refused => LeveeResults.Failure(refused.Error!),
        var sent => Results.LocalRedirect($"~/log-in{QueryString.Create("returnUrl", returnUrl ?? "").Add("flow", sent.Value.Flow)}"),
    });
// Signed in, the guest's work merged: the web's sign-in sends the person straight back, the address held to the web's own.
app.MapPost("/log-in/verify", async ([FromForm] string? code, [FromForm] string? flow, [FromForm] string? returnUrl,
    HttpContext http, CancellationToken ct) =>
    await http.SignInWithCodeAsync(code ?? "", flow, ct) is { IsSuccess: false } failed
        ? LeveeResults.Failure(failed.Error!)
        : Results.LocalRedirect($"~/sign-in{QueryString.Create("returnUrl", returnUrl ?? "")}"));
```
<!-- end-snippet -->

The page's GET renders its form, a step at a time, the link to Levee's sign-in beside it:

<!-- snippet: web-sign-in-again-form -->
```razor
@* The page: a phone number posted to the page, then, once a code is sent, the code posted to a step beneath it; each carries where to go back to. *@
@using Microsoft.AspNetCore.Components.Forms
<main class="mx-auto flex max-w-md flex-col gap-4 p-4">
    <h1 class="font-heading text-2xl font-semibold">Sign in again</h1>
    <form method="post" action="@($"{Http.Request.PathBase}/log-in{(Flow is null ? "" : "/verify")}")" class="flex flex-col gap-2">
        <AntiforgeryToken />
        <input type="hidden" name="returnUrl" value="@ReturnUrl" />
        @if (Flow is null)
        {
            <label for="phone" class="text-sm font-medium">Your phone number</label>
            <input id="phone" name="phone" type="tel" autocomplete="tel" class="rounded-control border border-input bg-background p-2" />
            <button type="submit" class="rounded-control bg-primary p-2 text-primary-foreground">Text me a code</button>
        }
        else
        {
            <input type="hidden" name="flow" value="@Flow" />
            <label for="code" class="text-sm font-medium">The code we texted you</label>
            <input id="code" name="code" inputmode="numeric" autocomplete="one-time-code" class="rounded-control border border-input bg-background p-2" />
            <button type="submit" class="rounded-control bg-primary p-2 text-primary-foreground">Sign in</button>
        }
    </form>
    @* What only the provider's pages do (a passkey, an external login): a plain link to Levee's sign-in, never boosted. *@
    @if (AnotherWay)
    {
        <a href="@($"{Http.Request.PathBase}/sign-in{QueryString.Create("returnUrl", ReturnUrl ?? "")}")">Sign in another way</a>
    }
</main>

@code {
    [CascadingParameter] public HttpContext Http { get; set; } = null!;

    [Parameter] public string? ReturnUrl { get; set; }

    [Parameter] public string? Flow { get; set; }

    [Parameter] public bool AnotherWay { get; set; } = true;
}
```
<!-- end-snippet -->

- **A web that signs in only on its own page.** One whose people sign in first-party alone, never on the provider's
  pages, sets `o.Paths.SignIn = null` beside its page: `MapLeveeSignIn` maps no provider sign-in, and everywhere Levee
  would send a browser to it goes to the page instead, `?returnUrl=` as ever (a sign-in that didn't finish, a guest
  start while a sign-in carrying the guest is still to be answered; a same-site step past its minute, with none).
  `MapLeveeSignIn` refuses to start with neither path named. Sign-out, the guest start and the same-site step stay
  mapped: a guest is still the provider's to make, with no page, and `[Authorize]`'s challenge is still ASP.NET's
  default, the provider's. A guest whose work a sign-in is still to move is moved by the page's first-party sign-in,
  which carries it as the provider's would. While its move is under way the provider answers the session's refresh as
  unavailable, so whenever the session is past its access token with its refresh asked and left unanswered (out of reach
  too) and the browser holds a guest's move still to be answered, the page and its steps run as no one, and nothing else
  does. A session store that can't be asked, or another replica's refresh still to be published, is no such wait: the
  page's posts and steps are refused 503 as the rest are. A move the provider never recorded, for a guest whose session
  ended, is answered as unavailable there, as it was through the provider's sign-in, the guest's work kept for the next.
  Signed in, the page answers with `LeveeSignIn.SignInAsGuest(returnUrl)`, which leaves anyone signed in who they are
  and sends them straight back to the address held to the web's own, as the provider's sign-in did ([the
  decision](decisions/a-web-signs-in-only-on-its-own-page.md)).

<!-- snippet: web-sign-in-first-party-only -->
```csharp
// Signed in only on the app's own page: no provider sign-in is mapped, and everywhere Levee would send a browser to
// sign in it goes to /log-in, a guest's work still to be moved included.
builder.Services.AddLeveeWeb(o => (o.Paths.SignIn, o.Paths.SignInAgain) = (null, "/log-in"));
var app = builder.Build();
// The page with no link to the provider's: there's none to sign in at.
app.MapGet("/log-in", (string? returnUrl, string? flow) =>
    new RazorComponentResult<Components.LogIn>(new { ReturnUrl = returnUrl, Flow = flow, AnotherWay = false }));
app.MapPost("/log-in", async ([FromForm] string? phone, [FromForm] string? returnUrl, HttpContext http, CancellationToken ct) =>
    await http.SendSignInCodeAsync(phone ?? "", ct) switch
    {
        { IsSuccess: false } refused => LeveeResults.Failure(refused.Error!),
        var sent => Results.LocalRedirect($"~/log-in{QueryString.Create("returnUrl", returnUrl ?? "").Add("flow", sent.Value.Flow)}"),
    });
// Signed in: a guest's start leaves anyone signed in who they are and sends them straight back, the address held
// to the web's own.
app.MapPost("/log-in/verify", async ([FromForm] string? code, [FromForm] string? flow, [FromForm] string? returnUrl,
    HttpContext http, CancellationToken ct) =>
    await http.SignInWithCodeAsync(code ?? "", flow, ct) is { IsSuccess: false } failed
        ? LeveeResults.Failure(failed.Error!)
        : LeveeSignIn.SignInAsGuest(returnUrl));
```
<!-- end-snippet -->

- **An endpoint signs its caller out** by returning `LeveeSignIn.SignOut(returnUrl)`: the acts of the sign-out's post
  (the refresh token revoked, the session's tokens cleared, the provider's session ended, so the next sign-in doesn't come straight back
  as the same person), then back to `returnUrl`, a path of the web's own (else `/`); a guest, which holds no sign-in in the
  browser at the provider, or no one, goes straight back; htmx is answered `HX-Redirect`; under Development's sign-in its cookie is cleared. The result checks no
  antiforgery token itself; the web checks it on the app's endpoint as on any post ([Antiforgery](#antiforgery)), so a
  form posting to it carries the page's (`<AntiforgeryToken />`, or htmx's header). An endpoint that signs out whoever
  asks is never a GET, which a link elsewhere reaches, signing out whoever follows it (logout CSRF); the landing below
  signs out only someone its own rule turns away. Its place is the app's own rule where the sign-in lands, never the
  sign-in decision of a web whose guests sign in ([the decision](decisions/a-web-endpoint-signs-someone-out.md)). The
  provider records it as the web's own sign-out does, the person's: a first-party session's end tells the app's
  `SignsOut` as one they asked for, since the provider keeps one record of how a session ended, not who chose it; an app
  that signs someone out by its own rule and needs that told apart records it itself, where its rule decides:

<!-- snippet: web-sign-out-landing -->
```csharp
// Where the sign-in lands: the app's own rule, checked once the person signed in, never in the sign-in decision. Someone in
// no tenant isn't signed in here: signed out, the provider's session with the web's, and sent on.
app.MapGet("/welcome", async (HttpContext http, LeveeClient platform, CancellationToken ct) => await platform.SendAsync(new MyTenants(), ct) switch
{
    // The platform not answering is no answer about the person: the page says so, and nobody is signed out.
    { IsSuccess: false } failed => LeveeResults.Failure(failed.Error!),
    { Value.Count: > 0 } => Results.LocalRedirect("~/notes"),
    _ => LeveeSignIn.SignOut($"{http.Request.PathBase}/no-tenant"),
});
```
<!-- end-snippet -->

- **Code that answers the request itself and ends the session** (a cookie event's own check, wrapped around Levee's
  `OnValidatePrincipal`, or an endpoint whose answer isn't a redirect) signs out of the session's scheme,
  `HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme)`, and an event rejects the principal too
  (`context.RejectPrincipal()`), so this request is no one as well:
  the session the store keeps is ended as a sign-out's is (over Levee.Identity's store, the provider's sign-in of it with
  it), its refresh token revoked beside it, and the next request is no one; a store that can't be asked leaves it as it
  was. It sends the browser through no provider's sign-out, so over another provider the next
  sign-in may come straight back as the same person: `LeveeSignIn.SignOut(returnUrl)` is the way where it can be the
  answer. Deleting the credential cookie ends nothing: the session it named stays in the store. A refusal before the
  sign-in's callback writes a session (the sign-in decision, `OnTokenValidated`) has none to end.

- **Who the session is, a person, staff or a guest,** is the web's to read without asking the platform: `User.LeveeCaller()`
  is `Caller.Person`, `Caller.Staff`, `Caller.Guest`, or null for no one (and for a session signed in before its provider
  named it, until it signs in again); which web each may sign into is the app's sign-in decision
  ([Sign-in](sign-in.md#staff-and-who-signs-into-which-web)). What the caller may do is still the platform's to decide:

<!-- snippet: web-caller -->
```razor
@* Who the session signed in, read from the web's own cookie: no call to the platform to know a guest from a person. *@
@switch (Http?.User.LeveeCaller())
{
    case Caller.Guest:
        <p class="text-sm text-muted-foreground">You're trying it as a guest: sign in to keep what you've made.</p>
        break;
    case null:
        @* The first write makes the guest, on the web's own server: browsing makes none. The form's key makes it once, however
           often the form is sent. *@
        <form method="post" action="try"><AntiforgeryToken /><GuestKey /><button class="rounded-control border border-input px-3 py-1">Try it first</button></form>
        break;
}
```
<!-- end-snippet -->

- **A web's test** signs in with `Levee.Testing`'s `LeveeWebSession.CookieAsync`: the cookie the web's own sign-in would
  have set, holding an access token of the test's, so its pages run as that caller and each platform call carries the
  token, with no provider. `generate web` writes this test for a web whose Host signs people in with Levee.Identity:

<!-- snippet: web-test-session -->
```csharp
// Signed in as the web's sign-in signs in, with no provider: the web's own cookie holding the caller's access token, which
// each platform call the page makes forwards as its bearer.
public static async Task SignInAsync(HttpRequestMessage request, IServiceProvider web) =>
    request.Headers.Add("Cookie", await LeveeWebSession.CookieAsync(web, "the-callers-token", ("sub", "ada"), ("levee_caller", "person")));
```
<!-- end-snippet -->

- **Adding Levee.Identity to an app whose web already exists:** the web's `Program.cs` registers
  `AddAuthentication().AddLeveeSignIn(builder.Configuration)` and maps `MapLeveeSignIn()` in every environment, in place of
  `AddLeveeDevelopmentSignIn` and `MapLeveeDevelopmentSignIn` (Development's stand-in, behind `IsDevelopment()`), and sets
  `Identity:ClientId` and `Identity:ClientSecret` in each environment's settings, and `Identity:Authority` in each but
  Development, where `dotnet levee dev` sets it. Its test's
  factory sets the same three (`web.UseSetting("Identity:Authority", "https://identity.test/")`, a provider never asked),
  and the test that posted to `/sign-in` sends the cookie above instead, asserting the platform was sent
  `Bearer the-callers-token`. A web generated after the Host references Levee.Identity.Host is written this way, and where
  the Tool registers its webs from its Development settings (`Identity:Webs`, as `new --sign-in` writes it), with its
  Development client there and in its own settings alike ([Sign-in](sign-in.md#from-the-scaffold)).
- **No sign-in at all:** a `--public` web, and every web `new` writes for a Host that serves no HTTP, forwards no
  credentials and registers no sign-in.

**Held:** an http provider outside Development refuses the first sign-in; its sign-out checks the page's antiforgery
token, and a `returnUrl` that isn't a path of the web's own is never followed, on any path that takes one: it's the web's
root, under its path base; a session whose refresh is refused ends,
in the session store, before anything of the app's runs; and no response, however late the browser receives it, writes or
deletes any session but the one it was for. No web decides who anyone is: the Host makes the principal from
the token ([LEVEE021](rules.md#levee021-who-an-operation-runs-as-is-decided-where-the-app-composes)). **You decide:**
the provider and the web's client (`Identity:Authority`, `ClientId`, `ClientSecret`), its paths and pages, whether and
where a guest is made, and where an endpoint signs its caller out.

### A page Levee's sign-in answers with

Every page a person reads on the way is the web's own component, rendered in its own layout (the layout component every
page renders inside, `Shell` here, [above](#you-write); a web whose document is still `App.razor`, as 0.14's was, moves it
into one first, [From 0.14 to 0.15](deploying.md#from-014-to-015)), named where it composes:
`o.Pages.SignOut<SignOut>()`, `SignInFailed<SignInFailed>()`, `SessionUnavailable<SessionUnavailable>()`, and
`DevelopmentSignIn<DevelopmentSignIn>()` beside Development's sign-in; a web that maps a consent names
`ConsentRefused<ConsentRefused>()` too ([a user's consent](connections.md#a-users-consent)). Each inherits `LeveePage<TState>`, and Levee gives
it what to say as `State`: its links (already under the path base), the request's trace id, and each form's action and
antiforgery token, which `<PostForm To="...">` renders around the web's own fields and button. `LeveePage<TState>` and
`<PostForm>` come with Levee.Web from Levee.Pages, the same a Host's own sign-in pages are written with
([Sign-in](sign-in.md#a-page-of-the-apps-own)):

<!-- snippet: web-sign-out-page -->
```razor
@* The sign-out's page, in the web's own layout: Levee gives it the form's action and token, or, for a browser carried here
   from another site, the one same-site step it takes first, a link alone, so the layout leaves its forms out then. *@
@inherits LeveePage<SignOutState>
<Shell Plain="@(State.Continue is not null)">
    <main class="mx-auto flex max-w-md flex-col gap-4 p-4">
        <h1 class="font-heading text-2xl font-semibold">Sign out</h1>
        @if (State.SignOut is { } signOut)
        {
            <p>Sign out of this browser: whoever is signed in here, and any sign-in still to finish, ends.</p>
            <PostForm To="signOut"><button type="submit" class="rounded-control bg-primary px-3 py-1 text-primary-foreground">Sign out</button></PostForm>
        }
        else
        {
            <p><a href="@State.Continue" data-no-prefetch class="underline">Continue to sign out</a></p>
        }
    </main>
</Shell>
```
<!-- end-snippet -->

A page of links alone (a sign-in that didn't finish, a session that couldn't be checked) renders as whoever the request
is, and never replaces the browser's antiforgery cookie: one the request didn't carry (the provider's answer arrives from
its own site, without the Strict cookie) is never set again by a token the layout asks for, since it's who the browser is
to its guest. So it carries no form of its own: the layout leaves its forms out (`Plain` here), and a form left in
would be refused as a stale token is. Its links start a sign-in or a sign-out, so none is fetched ahead
(`data-no-prefetch`):

<!-- snippet: web-sign-in-failed-page -->
```razor
@* A sign-in that didn't finish: links alone, so the layout is Plain, its forms left out. *@
@inherits LeveePage<SignInFailedState>
<Shell Plain="true">
    <main class="mx-auto flex max-w-md flex-col gap-4 p-4">
        <h1 class="font-heading text-2xl font-semibold">Sign-in didn't finish</h1>
        @if (State.FinishSignIn is { } finish)
        {
            <p>What you made on this browser went to the person who signed in on it before you. Sign in as them to finish, or sign out to sign in as someone else.</p>
            <p><a href="@finish" data-no-prefetch class="underline">Finish signing in</a></p>
            <p><a href="@State.SignOut" data-no-prefetch class="underline">Sign out</a></p>
        }
        else
        {
            <p>@(State.Refused ? "The sign-in was refused or interrupted before it came back here." : "The sign-in couldn't be finished just now.")</p>
            <p><a href="@State.TryAgain" data-no-prefetch class="underline">Try again</a></p>
        }
        <p class="text-sm text-muted-foreground">Trace id: <code>@State.TraceId</code></p>
    </main>
</Shell>
```
<!-- end-snippet -->

Each answers with its status: the sign-out page 200; a sign-in that didn't finish 400 (refused) or 502 (the provider
failing), its `TryAgain`, or, where the browser's work went to whoever signed in on it before, `FinishSignIn` and
`SignOut`; a session that couldn't be checked 503, `TryAgain` for a `GET`, or `FinishSignIn` and `SignOut` while a
sign-in carrying the guest is outstanding; Development's 200, or 422 with its `Error`. The same-site steps a sign-in and a
sign-out take have nothing to read, a refresh to the web's own path, and stay Levee's.

**Held:** each mapping refuses to start without its pages, with a path that isn't the web's literal own or one already
answered, and a registered sign-in never mapped
([startup checks](reference/startup-checks.md#webs)); a page's type is checked against its state by the compiler
(`LeveePage<SignOutState>`); a return address and the pages a header names are held to the web's path base. **You decide:**
where each path is, if not Levee's plain default; every page's words and layout; and which links a page offers of the
ones its state gives it.

### A session store of the web's own

A web whose provider isn't Levee.Identity keeps its sessions in a store it registers before it signs anyone in,
`builder.Services.AddSingleton<IWebSessionStore, YourStore>()`, over anything every replica of the web shares with an
atomic compare-and-swap (a Redis `WATCH` or script, a SQL row version, a conditional put): `ReadAsync(key)` answers the
record kept under the key, or none once it expired, and `WriteAsync(key, expected, record)` keeps the record only while
the one kept there is still the version `expected` names (none: none kept), answering false when another write came
first; a store that can't answer throws, and the request is refused 503 `session.unavailable`, its credential kept.
`RevokingAsync()` lists the keys of the unexpired records last written with `WebSessionRecord.Revoking`: a sign-out's
refresh token the provider hasn't acknowledged revoking, which every replica asks again each minute until it does, whether
or not the browser comes back (the record holding one is written to expire far ahead). Levee seals every record: the store
reads none. Without one, the web's sign-ins fail, logged at Error with the fix. There a refresh token goes to the provider
from one replica at a time, claimed in the store, and one whose answer may have been lost is never sent again: the session
holds while its access token does, then ends. Such a web says, as it composes sign-in, that its provider, asked to revoke a
refresh token, ends every token rotated from it too (RFC 9700's refresh token family), or never rotates one:
`AddLeveeSignIn(builder.Configuration, o => o.ProviderRevokesRotatedTokens = true)`; without it, the web refuses to start.
That's what ends a rotation no replica kept: the record a refresh is claimed on lists as `Revoking` while the claim holds,
so every replica's revoker finds it, and a claim no one published (its replica stopped, or its answer was lost) has the
token it refreshed queued and revoked, with or without the browser, and so does a session that ends while its refresh is
claimed. A successor answered after another replica took its claim as abandoned is never published, and is queued too. A
sign-in that replaces a session owes the provider no revocation of its own, a claimed rotation's included (the provider's
sign-in they came from may be the new session's too); what the replaced session owed already goes on with the new one. One
the web received and the store didn't take is held by the replica that received it, and written again on each pass of its
revoker, a minute apart, until the store takes it (published, or queued for revoking). A token is forgotten only once the
provider's revocation endpoint acknowledges it: one whose discovery names none keeps it, logged at Error. A record a replica
can't open yet (its key ring not refreshed) is written over by no sign-out, nor by a sign-in where it holds tokens to
revoke: the request is refused, `session.unavailable`, for a replica that can.

**Held:** every write to a session is conditional on the record the request read, so a late response changes nothing of a
later session, whatever store keeps it. **You decide:** the store, and where its records live.

## Antiforgery

Every request that isn't a GET (or a HEAD, OPTIONS or TRACE) carries the page's antiforgery token, whatever it binds:
`<ViteAssets />` writes it into a meta tag, and the runtime sends it as a header on each request htmx makes. A plain form
(no htmx) carries it as Blazor's `<AntiforgeryToken />`. Without it, or with one no longer valid, the request is refused
400, `antiforgery.invalid` ([error codes](reference/errors.md)), and nothing it would have sent reaches the platform. The
refusal is answered as any failure is ([Failures and 422](#failures-and-422)): to htmx, the problem with its code; to a
plain form's post, the status alone, its body the app's status page's.

- **A sign-in mid-page** hands the page a token for its new caller: `HttpContext.RotateAntiforgery(user)` in the
  endpoint that signed in, so the next request isn't refused. The runtime puts it in htmx's header and in the field of
  every form on the page whose every submission is a POST to this origin beneath the web's path base (never another
  origin's, a path outside the base, nor a GET's, which would put it in a URL), so a plain form posted next carries it too.
  At the base `/`, that's every path of the origin: a web sharing its origin with another app mounts beneath a base.
- **A post from elsewhere** (a payment provider's return) is an endpoint that says so, `DisableAntiforgery()`.
- **Each web's cookie is its own,** `.Levee.Antiforgery.<ApplicationName>` (`IHostEnvironment.ApplicationName`), so two
  webs on localhost, whose key rings differ, never read each other's token. A web that names the cookie itself
  (`AddAntiforgery(o => o.Cookie.Name = ...)`) keeps its name, but for a name under ASP.NET's own `.AspNetCore.Antiforgery.`
  prefix, which is read as ASP.NET's default and named by Levee as any other. In Development every cookie Levee.Web names (antiforgery, the
  session's credentials, the Development sign-in's) is named for its checkout too, `.<checkout>` after the web's name, eight
  characters of its content root's hash: two checkouts of one app run on localhost at once, each with keys the other can't
  open, and neither reads, overwrites or clears the other's. Nothing outside Development changes. The Identity Host's own
  cookies are ASP.NET Identity's: two checkouts' Hosts signed into in one browser sign each other's person out of the Host
  (the webs' sessions hold); a browser profile per checkout keeps them apart.
- **The key ring** that protects the tokens and the sign-in's cookie is the web's own state, kept where it composes,
  so every instance reads the same keys and a restart doesn't sign anyone out:

<!-- snippet: web-key-ring -->
```csharp
// The key ring is the framework's own state (antiforgery, cookies), not the app's: the web keeps it itself.
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(builder.Configuration["Keys:Directory"]!))
    .ProtectKeysWithCertificate(X509CertificateLoader.LoadPkcs12FromFile(builder.Configuration["Keys:Certificate"]!, builder.Configuration["Keys:Password"]));
```
<!-- end-snippet -->

`PersistKeysTo*`, `ProtectKeysWith*` and `UnprotectKeysWithAnyCertificate` (a certificate rotated out) may make the
directory and the certificate in their arguments; anything else a web reads is still held
([LEVEE012](rules.md#levee012-the-core-and-a-web-do-no-io-of-their-own)).

## When not to use Levee.Web

Levee.Web renders on the server, and that suits what most screens are: forms, lists, dashboards, live status. Each one
shows what the platform answered and sends what the reader did, and the server stays the one source of what a page
shows. Some screens don't fit that. An editor-heavy screen has rich local state, and every keystroke changes a large
model the browser holds (a document editor, a diagram, a spreadsheet). A round trip per change is too slow for it, and a
morph would fight it. Such a screen takes one of two shapes:

- **An island in an element,** inside a Levee web. A component library (Preact, React, Lit) renders the screen into
  the element's children, which the element owns (`static override readonly owns = 'children'`), so a morph leaves
  them. The element mounts it in `connected(signal)` and unmounts it as the signal aborts. Everything around the island
  stays server-rendered: the page, the form that saves it, the list it came from.
- **A separate frontend,** a project of the `Web` role that doesn't reference `Levee.Web` (a Vite and React app, served
  by its own host). It's still thin: the role holds its references, its packages and its I/O, so it reaches the
  platform only through `Levee.Client`. `Levee.Web`'s rules don't apply, since it references nothing they hold.

An island is the element's own: it starts from what the server rendered, a field of the form it's in, writes its model
back to that field, and the form saves it with htmx:

<!-- snippet: web-island -->
```ts
import { LeveeElement } from 'levee';
import { h, render } from 'preact';
import { useState } from 'preact/hooks';

interface Props {
  readonly initial: readonly string[];
  readonly changed: (paragraphs: readonly string[]) => void;
}

/** The island's own model: paragraphs the reader adds and edits, held in the browser as they type. */
function Paragraphs({ initial, changed }: Props) {
  const [paragraphs, setParagraphs] = useState(initial);
  const update = (next: readonly string[]): void => {
    setParagraphs(next);
    changed(next);
  };
  return h('div', { class: 'flex flex-col gap-2' }, [
    ...paragraphs.map((text, index) =>
      h('textarea', {
        key: index,
        value: text,
        'aria-label': `Paragraph ${index + 1}`,
        class: 'rounded-control border border-input bg-background p-2',
        onInput: (event) => update(paragraphs.map((p, i) => (i === index ? (event.currentTarget as HTMLTextAreaElement).value : p))),
      }),
    ),
    h('button', { type: 'button', class: 'self-start text-sm text-primary', onClick: () => update([...paragraphs, '']) }, 'Add a paragraph'),
  ]);
}

/**
 * An island: a screen whose every keystroke changes a model the browser holds, rendered by Preact into the children the
 * element owns. It starts from the field the server rendered, writes back to it, and the form it's in saves it with htmx.
 */
export default class XEditor extends LeveeElement {
  // Preact renders what's inside, so a morph that brings the page up to date leaves it as the reader has it.
  static override readonly owns = 'children';

  protected connected(signal: AbortSignal): void {
    const field = this.querySelector('textarea[name]');
    const island = this.querySelector<HTMLElement>('[data-island]');
    if (!(field instanceof HTMLTextAreaElement) || island === null) return;
    field.hidden = true;
    const changed = (paragraphs: readonly string[]): void => {
      field.value = paragraphs.join('\n\n');
    };
    render(h(Paragraphs, { initial: field.value.split(/\n{2,}/), changed }), island);
    // Unmounted with the connection: a swap that takes the element away ends the island with it.
    signal.addEventListener('abort', () => render(null, island));
  }
}
```
<!-- end-snippet -->

<!-- snippet: web-island-markup -->
```razor
@* The server renders the field and the form; <x-editor> mounts the island over the field, and the form saves what it wrote. *@
<HxForm Post="@SaveNote.For(Tenant)" class="flex flex-col gap-2">
    <input type="hidden" name="id" value="@Id" />
    <x-editor class="block">
        <textarea name="text" aria-label="Note" class="rounded-control border border-input bg-background p-2"></textarea>
        <div data-island></div>
    </x-editor>
    <button type="submit" class="rounded-control bg-primary p-2 text-primary-foreground">Save</button>
</HxForm>
```
<!-- end-snippet -->

- **LEVEE031 holds the web's own code, not a library's.** An element never writes HTML or builds DOM itself
  (`innerHTML`, `document.createElement`). What a library renders into children the element owns is the library's, as
  Chart.js's canvas is, and it escapes what it renders. The island's components describe what to render (`h('textarea',
  ...)`), and Preact makes it.
- **The other rules still hold the island.** It fetches nothing of its own (LEVEE032): it starts from what the server
  rendered and saves through the form htmx posts. Its library's weight counts against the budget of every page that
  shows it (LEVEE034). This one is about 6 KB gzipped, Preact and its hooks included. React with its DOM renderer is
  45 KB or more, over the default budget on its own, so a web that takes it raises the budget on purpose.
- **Keep the island small.** Only the part where every keystroke matters is the island: the editor, not the page around
  it, its navigation or its save. A screen that grows islands until little is left server-rendered is the second shape,
  and is better written as one.

## What holds it

- **The `Web` role, whatever a web renders with:** its references are Kernel, Contracts, Client and other webs, never
  Application, Domain, an adapter, `Levee.Http`, `Levee.AspNetCore` or `Levee.Mcp`
  ([LEVEE002](rules.md#levee002-a-role-references-only-what-it-may)); its packages are an allowlist of what serving
  pages takes, so a vendor's SDK, EF Core, Npgsql or Polly fails the build
  ([LEVEE008](rules.md#levee008-the-core-and-a-web-reference-only-the-packages-they-may)); it does no I/O of its own but
  the key ring ([LEVEE012](rules.md#levee012-the-core-and-a-web-do-no-io-of-their-own)); its client is typed by every
  Contracts catalog it references, never one of several
  ([LEVEE188](rules.md#levee188-a-webs-client-sends-every-contracts-catalog-it-references)). Why: [a web is a driving
  adapter](decisions/a-web-is-a-driving-adapter.md).
- **`Levee.Web`'s rules, in a project that references it.** In the build: static rendering, never streamed
  ([LEVEE025](rules.md#levee025-a-web-renders-on-the-server-statically)), no scoped CSS
  ([LEVEE026](rules.md#levee026-a-webs-styles-are-tailwinds-linked-in-the-head)), every tag its element and every
  element its tag ([LEVEE027](rules.md#levee027-every-elements-tag-has-its-file-and-every-element-file-its-tag)), htmx
  wired by its components to typed fragments and to the page's stream, never by hand, each fragment's route one its URL
  can be written for, each value a parameter, and each event a response raises typed for an element
  ([LEVEE035](rules.md#levee035-htmx-is-wired-by-leveewebs-components-to-typed-fragments);
  [the decision](decisions/web-htmx-is-typed.md)), each of a post's other parameters a field its form binds
  ([LEVEE158](rules.md#levee158-a-post-fragments-parameters-are-its-forms-fields)), what a component shows loaded before it renders, never awaited in
  `OnInitializedAsync` ([LEVEE036](rules.md#levee036-a-component-loads-what-it-shows-before-it-renders);
  [the decision](decisions/web-fragments-load-first.md)), a component's image shown only through its member
  ([LEVEE042](rules.md#levee042-a-components-image-is-shown-through-its-member)), the scripts' rules, LEVEE026 and LEVEE028 to LEVEE033, and
  the web's TypeScript, `tsc` against the events the build wrote, above; `dotnet publish` checks its TypeScript again
  before `vite build`. In Levee's Vite plugin, as Vite serves and `vite build` and `dotnet publish` bundle: the scripts'
  rules again, and a page's budget, LEVEE034, which only a bundle can measure.
- **At start:** every fragment's route values and a post's fields bound to its parameters, Node.js present and new enough, pnpm (or corepack) when the web's packages are installed, the web's Vite
  project where it's looked for, and, outside Development,
  Vite's manifest with every file it links, and every component image its pages show
  ([startup checks](reference/startup-checks.md#webs)); and no Development
  sign-in, on the web or the Host, outside Development ([startup checks](reference/startup-checks.md#security)); every
  path a mapping answers at a literal path of the web's own and no other's, every page its sign-in answers with named,
  and a sign-in registered only if it's mapped ([startup checks](reference/startup-checks.md#webs)).
- **In the browser:** a tag with no element, a morph with no extension and a page with more than one stream are said in
  the console, and in development, a morph putting back what a script changed in an element that doesn't own it. The
  class names a web's markup uses aren't checked against the theme
  ([held](decisions/web-design-system-class-check.md)). Levee's own tests hold the runtime in Chromium, Firefox and
  WebKit ([the decision](decisions/web-browser-scenarios.md)).

## Your choice

- **The theme:** each web's `LeveeTheme`, and a role of the app's own in `Colors`.
- **The budget:** `levee({ scriptBudget: n })` in `vite.config.ts`, raised only for what has to run in the browser.
- **The prefix:** a web's elements' tags (`x-` by default, as its files name them; `<LeveeElementPrefix>` before its
  first).
- **The sign-in:** the authentication handler is the app's (a cookie, OpenID Connect saving its tokens), and so is the
  Host's (`JwtBearer`); `ForwardCredentials` forwards the access token the sign-in saved, and the platform makes the
  caller from it ([Signing in](#signing-in)). Development's stand-in is Levee's, and holds only there; what it asks for
  is the app's. Where Levee answers (`LeveeWebOptions.Paths`, plain defaults it moves) and every page a person reads on the way
  (`LeveeWebOptions.Pages`), in the web's own layout; whether a guest is made on the
  web's server or by a link, and on which action.
- **Where Vite runs, and how long it may take:** [`LeveeWebOptions`](reference/options.md#leveeweboptions).
- **A live page's burst:** `LeveeWebOptions.LiveCoalesce`, how long a stream waits for changes that come together.
- **View transitions and prefetch:** on, `LeveeWebOptions.ViewTransitions` and `LeveeWebOptions.Prefetch` (`None`,
  `Conservative`, `Moderate`, `Eager`); one swap's `transition:false`, one link's `data-no-prefetch`.
- **What an element owns:** its class's `static owns`, or `data-client-owned` on the markup, per element.
- **The package manager:** pnpm, as Levee writes it; an app that commits npm's or yarn's lockfile instead is installed
  with that manager ([the decision](decisions/web-packages-are-one-pnpm-workspace.md)).
- **Another stack:** a web that renders with something else (React, Razor Pages) holds the `Web` role all the same, its
  references, packages and I/O; `Levee.Web`'s rules hold only a project that references it
  ([When not to use Levee.Web](#when-not-to-use-leveeweb)).

## Not here

- [A web with more than one Vite entry](decisions/web-one-script-and-one-stylesheet.md): one script and one
  stylesheet; a page's own script is an element, its own styles Tailwind's classes or `main.css`.
- [A web's element tags checked across every project that renders its markup](decisions/web-markup-checked-in-the-webs-own-razor.md):
  an element lives with the markup that shows it, in the web whose `ui/` builds it.
- [A default `display: block` for every element](decisions/web-element-display-default.md): say it on the tag, or in
  `main.css`.
- [A page streamed as it renders](decisions/web-stream-rendering.md): the page is sent at once, and what waits on the
  platform is a region that asks for itself (`<HxRegion Get="@...">`).
- [A tooltip shown on hover, with no script](decisions/web-hover-tooltips.md): a toggletip, a popover its button opens;
  `title` for a plain hint.
- [Every class a web's markup names checked against the theme](decisions/web-design-system-class-check.md): a class
  the theme doesn't produce renders nothing, which the page shows; name the theme's roles and steps.
- [An editor-heavy screen rendered in the browser](decisions/web-editor-heavy-screens.md): an island in an element
  that owns its children, or a separate frontend under the `Web` role
  ([When not to use Levee.Web](#when-not-to-use-leveeweb)).
- [`dotnet levee dev` failing with many worktrees on macOS](decisions/dev-with-many-worktrees-on-macos.md): the SDK's
  watcher; `DOTNET_USE_POLLING_FILE_WATCHER=1` where `dev` runs ([The dev loop](#the-dev-loop)).
- [A region's own content on a failed fetch](decisions/a-regions-own-failure.md): the layout's `<levee-failure>`, or the
  fragment's own content.
- [Shadows' dark values and spacing by width](decisions/theme-shadows-and-spacing-in-dark-mode-and-by-width.md): the
  web's `main.css`.
- [Font preloads written by `<ViteAssets>`](decisions/font-preloads-in-vite-assets.md): the layout's own, from
  `ui/public/` under the web's asset paths (`LeveeWebPaths.Assets`, `DevelopmentAssets` in Development).
