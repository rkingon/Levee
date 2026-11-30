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
pages mapped after the app's own sign-in:

<!-- snippet: web-compose -->
```csharp
// Pages rendered on the server, htmx's antiforgery and fragments, and the web's Vite: run by dotnet watch, built by dotnet publish.
builder.Services.AddLeveeWeb();
```
<!-- end-snippet -->

<!-- snippet: web-client -->
```csharp
// The platform is reached only through its typed client, and the signed-in user's token goes with each call.
builder.Services.AddLeveeClient(LeveeCatalog.Catalog, http => http.BaseAddress = new Uri(builder.Configuration["Platform"]!))
    .AddHttpMessageHandler<ForwardAccessToken>();
builder.Services.AddTransient<ForwardAccessToken>().AddHttpContextAccessor();
```
<!-- end-snippet -->

<!-- snippet: web-map -->
```csharp
app.UseAuthentication();
app.UseAuthorization();
app.MapNotes();
// The pages, and what serves them: Vite in Development, its build everywhere else; antiforgery on every request but a GET.
app.MapLeveeWeb<App>();
```
<!-- end-snippet -->

The layout, the root component every page renders inside:

<!-- snippet: web-layout -->
```razor
<!DOCTYPE html>
<html lang="en">
<head>
    <meta charset="utf-8" />
    <meta name="viewport" content="width=device-width, initial-scale=1" />
    <title>Notes</title>
    @* The brand's roles before the stylesheet that reads them, so the first paint has both. *@
    <ThemeVariables Theme="Brand.Theme" />
    <ViteAssets />
</head>
<body class="bg-background font-sans text-foreground">
    <Routes />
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
```
<!-- end-snippet -->

A page, its route a template the app's events group by:

<!-- snippet: web-page -->
```razor
@page "/{tenant}/notes"

<main class="mx-auto flex max-w-2xl flex-col gap-4 p-4">
    <h1 class="font-heading text-2xl font-semibold">Notes</h1>
    <NoteForm Tenant="@Tenant" />
    @* One stream per page; the list fetches itself again each time the stream says notes changed. *@
    <div hx-ext="sse" sse-connect="/@Tenant/notes/live">
        <div hx-get="/@Tenant/notes/list" hx-trigger="load, sse:notes" hx-swap="morph:innerHTML" hx-ext="morph"></div>
    </div>
</main>

@code {
    [Parameter] public string Tenant { get; set; } = "";
}
```
<!-- end-snippet -->

What it asks the server for, once it's shown: an endpoint that sends an operation through the `LeveeClient` and answers
the component that renders it, or the failure as the browser should see it:

<!-- snippet: web-fragment -->
```csharp
// The operation sent as the page's caller; its answer rendered as a fragment, its failure as the browser should see it.
app.MapGet("/{tenant}/notes/list", async (string tenant, LeveeClient platform, CancellationToken ct) =>
    LeveeResults.Answer(await platform.SendAsync(new ListNotes(tenant), ct), notes => LeveeResults.Fragment<NoteList>(new { Notes = notes })));
```
<!-- end-snippet -->

What a page shows, the platform answered: the web holds no state of the app's, and whatever it renders, the operation
authorized, scoped and audited.

## The stack, and why

- **Razor components, rendered on the server, statically.** One page model, server-side state the platform already
  holds, and no circuit or WebAssembly: an interactive render mode is a socket per tab and a second way to do everything
  ([LEVEE025](rules.md#levee025-a-web-renders-on-the-server-statically)).
- **htmx, with idiomorph,** for what changes after the first paint: the markup says what to fetch and where it goes, and
  the server answers HTML. A morph keeps what the browser holds (focus, a caret, what the client owns) where a swap
  would replace it.
- **Vite,** run by the host in development and built by `dotnet publish`: modules reloaded as they're edited, and hashed
  files linked from its manifest in production. Nothing ships to npm: the package's runtime and Vite plugin are copied
  into the web's `ui/.levee` by its build.
- **Tailwind v4, over a theme of roles.** One stylesheet serves every brand; the markup says what a thing is
  (`bg-primary`), never what it looks like ([Styles and the theme](#styles-and-the-theme)).
- **Scripts as elements,** light-DOM custom elements loaded by tag, chosen over attribute-named behaviors and Stimulus by
  [the web strategies trial](decisions/web-scripts-are-elements.md).

Node.js 20.19 or 22.12 and later is a prerequisite of a web, and so is pnpm (or corepack, which ships with Node.js and
provides the pnpm the app pins), checked as it starts and as it's published, each with its `Fix:`.

## Several webs, and the shared Web project

An app has as many webs as it serves, each a project of the `Web` role with its own `ui/`, its own layout and, when it
looks different, its own `LeveeTheme`. `dotnet levee new` takes the webs an app starts with, and
`dotnet levee generate web` adds one: its Vite project, a page sending an operation, a form answering a 422, an element,
a live page when Contracts has a subscription a route can carry, and a test rendering them.

What every web of the app shares (the handler that forwards the browser's credentials, the client's registration, a
component they all render) goes in a Web project of the app's own, a library of the same role that each web references:
a web references Kernel, Contracts, Client and other Web projects, and only a test or another web references it
([LEVEE002](rules.md#levee002-a-role-references-only-what-it-may)). The first web `generate web` writes also writes it,
`src/<App>.Web`: the theme, the handler, the page-wide elements in a component (`<PageWide />`), and an element more than
one web shows, in its own `ui/src/elements`. Each web's Vite loads the shared project's elements by tag beside its own and
holds them to the same rules, and Tailwind scans its markup; a web's tag resolves against both, and a shared element no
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

## The dev loop

`dotnet watch` on the web is the development command. In Development the host runs the web's Vite (installing when its
`node_modules` has no Vite, where its lockfile is, with the manager it names) and serves it from its own origin under
`/_vite/`, its HMR websocket included: a change to a `.razor` file reloads the page through `dotnet watch`, a change to
a script or a stylesheet through Vite. Vite's output is the host's log, and it stops with the host. `dotnet levee dev`
runs every Host and web of the app at once, installing first, once at the root, what any web is missing, so no two
hosts install the workspace together ([the CLI](reference/cli.md)).

No port is fixed. Each process `dev` runs listens on its own: `--port Store=5101`'s, else the one its
`launchSettings.json`'s `applicationUrl` names, else the one it had last time (remembered in the app's
`.levee/dev-ports.json`, which ignores itself) while it's free, else a free one from 5100 up, past what macOS holds
(AirPlay's 5000 and 7000). A port named on purpose that's taken refuses the run, naming what holds it; a remembered one
that's taken moves, and the list says so. Each web is given the Host's URL as its `Platform`, and once every process
listens, `dev` lists where to open each. The scaffold's `applicationUrl` is `http://127.0.0.1:0`: a project run alone
(`dotnet watch` on it) takes a free port and logs it, and a web run alone without `Platform` set refuses to start,
saying to set it or run `dotnet levee dev`.

The lockfile is the nearest from the web's `ui/` up to the app's root (the directory with its solution), and names the
manager: `pnpm-lock.yaml` pnpm's, `package-lock.json` npm's, `yarn.lock` yarn's, so an app on npm keeps it; with none,
pnpm. Development installs as you would by hand (`pnpm install`), bringing the lockfile up to date with a web just
added; a publish installs exactly what it says.

`dotnet publish` builds the assets: the package's `LeveeWebBuildUi` target installs from the lockfile
(`pnpm install --frozen-lockfile` at the root, once for every web a build publishes) and runs the web's own
`vite build` into `wwwroot/dist`, whose files are named for their content and served cached for good. A Dockerfile with
a Node stage of its own sets `LeveeWebSkipUi=true` and copies `wwwroot/dist` in; that stage installs at the root, from
its `package.json`, `pnpm-workspace.yaml` and `pnpm-lock.yaml` (`corepack enable`, then
`pnpm install --frozen-lockfile`). Outside Development, a web starts only with Vite's manifest, its entries and every
file they link ([startup checks](reference/startup-checks.md#webs)). Where Vite runs, its port and how long the host
waits for it are [`LeveeWebOptions`](reference/options.md#leveeweboptions).

The Vite project, `ui/` beside the project file:

<!-- snippet: web-vite -->
```ts
import tailwindcss from '@tailwindcss/vite';
import { defineConfig } from 'vite';
import levee from './.levee/vite.js';

// Levee's plugin, copied into ui/.levee by the build: the entries, the runtime as 'levee', and the scripts' rules.
export default defineConfig({ plugins: [levee(), tailwindcss()] });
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

declare global {
  interface HTMLElementTagNameMap {
    'x-ago': XAgo;
  }
}
```
<!-- end-snippet -->

<!-- snippet: web-element-markup -->
```razor
@* The server renders the time; <x-ago> says it relative to now. A morph leaves what the element wrote. *@
<x-ago data-client-owned="children" class="text-sm text-muted-foreground">
    <time datetime="@note.CreatedAt.ToString("O", CultureInfo.InvariantCulture)">@note.CreatedAt.ToString("u", CultureInfo.InvariantCulture)</time>
</x-ago>
```
<!-- end-snippet -->

- **The loader** is the only thing that defines an element: it loads a tag's module the first time a page shows it,
  however the tag arrived (the first paint, a swap, a cloned template, a history restore, a morph that moves it). A tag
  with the web's elements' prefix and no file is a typo, refused by the build
  ([LEVEE027](rules.md#levee027-every-elements-tag-has-its-file-and-every-element-file-its-tag)); a web's first element
  can name its prefix beforehand with `<LeveeElementPrefix>`.
- **A connection's work ends with it.** `connected(signal)` runs each time the element joins the page, and everything it
  sets up through `this.on`, `this.every`, `this.later` and `this.observe`, or with `signal`, ends when it leaves.
- **A morph keeps what the client owns.** One policy for every element: the attributes its `data-client-owned` names
  (`hidden aria-expanded`), or its children when it names `children`, are left as the browser has them; the server
  renders the rest.
- **What spans the page is an element in the layout:** `<levee-toasts>` (a response's `HxToast`), `<levee-failure>` (a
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
own code, under `node_modules`, isn't held. A page's script, its entry and the elements its tags load, stays within the
web's budget ([LEVEE034](rules.md#levee034-a-pages-script-stays-within-its-budget)), which needs the bundle, so only
`vite build` (and `dotnet publish`) holds it.

The build runs the script rules over the web's `ui/src` and its shared projects' with Node.js, from the web's installed
packages (Vite's parser), again only when a script changed. Without Node.js on the build's PATH, or before the
packages are installed, it warns that they didn't run (`LeveeWebScripts`) and says how to fix it, and
`dotnet levee check` isn't green until they have; `<LeveeWebCheckScripts>false</LeveeWebCheckScripts>` turns them off
for a web whose scripts something else holds (its own `vite build` in CI).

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
- **A morph is scoped:** `hx-ext="morph"` where one is used, with `hx-swap="morph"` (its outer HTML) or
  `morph:innerHTML`; a morph with no extension around it is said in the console, and refused in development.

The server's side of the conversation is `HtmxRequestExtensions` (`IsHtmx`, `WantsFragment`, `HtmxTrigger`) and
`HtmxResponseExtensions` (`HxTrigger`, `HxToast`, `HxRetarget`, `HxReswap`, `HxLocation`, `HxRedirect`, `HxRefresh`,
`HxPushUrl`, `HxReplaceUrl`).

## Live pages

A page follows a subscription by signals: one stream per page, opened as the page's caller, each item an event that what
the page shows fetches itself again on, so the server stays the one source of what's shown. The endpoint:

<!-- snippet: web-live -->
```csharp
// One stream per page, as its caller: each note that changes is an event the list fetches itself again on.
app.MapGet("/{tenant}/notes/live", (string tenant, LeveeClient platform) =>
    platform.Live(new WatchNotes(tenant), note => LiveEvent.Changed("notes", note.Id.ToString())));
```
<!-- end-snippet -->

The page connects to it once (`hx-ext="sse" sse-connect`) and the list re-fetches on `hx-trigger="sse:notes"`, as the
page above does. Content that streams as it's made (a reply as it's written) comes as HTML instead: `LiveEvent.Html`,
rendered with `Fragments.RenderAsync<T>()` and swapped where `sse-swap` names it.

- **One stream per page,** which every live element on it shares; a page that opens more is said in the console in
  development.
- **Ended for a reason that may pass** (the platform out of reach), the browser opens it again after
  `LeveeWebOptions.LiveRetry` and reads it whole again.
- **Ended for good** (the caller signed out or lost access, at a recheck), its last event is `levee:closed` with the
  problem: the browser closes it rather than open it again, and `<levee-failure>` shows why. The platform rechecks an
  open stream as it does any other ([Subscriptions](subscriptions.md#opening-and-rechecking)).
- **Kept open through proxies:** an idle stream sends a keep-alive every `LeveeWebOptions.LiveKeepAlive`.

## Failures and 422

A form posts with htmx and is answered in its own place. Refused by the web or by the platform, it comes back as it was
sent, 422, saying what's wrong:

<!-- snippet: web-form -->
```csharp
// Refused by the web or by the platform, the form comes back as it was sent, answered 422, saying what's wrong.
app.MapPost("/{tenant}/notes", async (string tenant, [FromForm] Guid id, [FromForm] string? text, LeveeClient platform, HttpResponse response,
    CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(text))
    {
        return LeveeResults.Invalid<NoteForm>(new { Tenant = tenant, Id = id, Text = text, Error = "Write something first." });
    }
    var created = await platform.SendAsync(new CreateNote(id, tenant, text), ct);
    return LeveeResults.Answer(created,
        _ =>
        {
            response.HxToast("Saved.");
            return LeveeResults.Fragment<NoteForm>(new { Tenant = tenant });
        },
        invalid: refused => LeveeResults.Invalid<NoteForm>(new { Tenant = tenant, Id = id, Text = text, Error = refused.Message }));
});
```
<!-- end-snippet -->

<!-- snippet: web-form-markup -->
```razor
<form hx-post="/@Tenant/notes" hx-target="this" hx-swap="outerHTML" class="flex flex-col gap-2">
    @* The note's id, kept across a 422: sent twice, it conflicts rather than writes a second note. *@
    <input type="hidden" name="id" value="@Id" />
    <label for="note-text" class="text-sm font-medium">Note</label>
    <textarea id="note-text" name="text" aria-invalid="@(Error is null ? "false" : "true")" aria-describedby="note-text-error"
              class="rounded-control border border-input bg-background p-2">@Text</textarea>
    @if (Error is not null)
    {
        <p id="note-text-error" class="text-sm text-destructive">@Error</p>
    }
    <button type="submit" class="rounded-control bg-primary p-2 text-primary-foreground">Save</button>
</form>

@code {
    [Parameter, EditorRequired] public string Tenant { get; set; } = "";

    [Parameter] public Guid Id { get; set; } = Guid.NewGuid();

    [Parameter] public string? Text { get; set; }

    [Parameter] public string? Error { get; set; }
}
```
<!-- end-snippet -->

- **`LeveeResults.Answer(result, ok, invalid)`** answers a success through `ok`, a validation failure through `invalid`
  (the form again, its error from the platform's `Error`: `Message`, and each field's in `Fields`, an
  `IReadOnlyDictionary<string, IReadOnlyList<string>>` by the field's path), and any other failure as
  `LeveeResults.Failure(error)`.
- **A failure, to htmx,** is the problem (`application/problem+json`) at its kind's status, which `<levee-failure>`
  shows with its trace. Signed out, the page reloads so the sign-in takes over. **To a whole page** it's the status
  alone, for the app's status pages (`UseStatusCodePagesWithReExecute`).
- **Focus follows the refusal:** `<levee-focus>` moves to the first field marked `aria-invalid="true"`, whose
  description is its error.
- **A form sent twice is written once:** the note's id is the form's, rendered with it and kept across a 422, so a
  second submit of the same note is the operation's own conflict. A transient failure is the `LeveeClient`'s to retry,
  under the idempotency key it keeps across attempts ([A typed client](clients.md#a-typed-client)); a retry wrapped
  around it sends the write again under another key.

## Signing in

The web holds its user's session, and the platform decides who they are. The web signs its user in (its own cookie,
over the app's identity provider) and keeps the access token the sign-in saved; `ForwardCredentials`, in the shared Web
project, sends it with each platform call as a bearer token (`await http.GetTokenAsync("access_token")`); the Host
authenticates it and makes the principal (`Authentication.Principal`, a `Member` of the token's tenant). No web decides
who anyone is, and a browser never sends the platform a credential of its own.

Before the identity provider is wired, Development has a stand-in for both sides, which `generate web` and `new` write:

- **The web:** `AddAuthentication().AddLeveeDevelopmentSignIn()` and `app.MapLeveeDevelopmentSignIn()`.
  `/_levee/sign-in` asks who you are, a subject and a tenant, no password, and signs you in with a cookie holding a
  Development token, which `ForwardCredentials` forwards as it would the provider's. `POST /_levee/sign-out` signs out.
- **The Host:** `AddAuthentication().AddLeveeDevelopment()` and `app.UseAuthentication()` before `MapLeveeOperations`:
  a Development token is the caller, with the claims `sub` and `tenant`, so an operation a member may send runs as them,
  in their tenant only, as the scaffold's `AccessPolicy` grants it.
- **Only in Development.** Each is registered behind `builder.Environment.IsDevelopment()`, and each refuses to start
  anywhere else ([startup checks](reference/startup-checks.md#security)): the token is unsigned, whoever a request says it
  is. Outside Development the same places hold the app's own: the web's cookie with OpenID Connect (`SaveTokens`, so the
  same `ForwardCredentials` forwards its access token) and the Host's `JwtBearer` validating it.

## Antiforgery

Every request that isn't a GET carries the page's antiforgery token, whatever it binds: `<ViteAssets />` writes it into a
meta tag, and the runtime sends it as a header on each request htmx makes. A plain form (no htmx) carries it as
Blazor's `<AntiforgeryToken />`. Without it, or with one no longer valid, the request is refused 400,
`antiforgery.invalid` ([error codes](reference/errors.md)), and nothing it would have sent reaches the platform.

- **A sign-in mid-page** hands the page a token for its new caller: `HttpContext.RotateAntiforgery(user)` in the
  endpoint that signed in, so the next request isn't refused.
- **A post from elsewhere** (a payment provider's return) is an endpoint that says so, `DisableAntiforgery()`.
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

## What holds it

- **The `Web` role, whatever a web renders with:** its references are Kernel, Contracts, Client and other webs, never
  Application, Domain, an adapter, `Levee.Http`, `Levee.AspNetCore` or `Levee.Mcp`
  ([LEVEE002](rules.md#levee002-a-role-references-only-what-it-may)); its packages are an allowlist of what serving
  pages takes, so a vendor's SDK, EF Core, Npgsql or Polly fails the build
  ([LEVEE008](rules.md#levee008-the-core-and-a-web-reference-only-the-packages-they-may)); it does no I/O of its own but
  the key ring ([LEVEE012](rules.md#levee012-the-core-and-a-web-do-no-io-of-their-own)). Why: [a web is a driving
  adapter](decisions/a-web-is-a-driving-adapter.md).
- **`Levee.Web`'s rules, in a project that references it.** In the build: static rendering
  ([LEVEE025](rules.md#levee025-a-web-renders-on-the-server-statically)), no scoped CSS
  ([LEVEE026](rules.md#levee026-a-webs-styles-are-tailwinds-linked-in-the-head)), every tag its element and every
  element its tag ([LEVEE027](rules.md#levee027-every-elements-tag-has-its-file-and-every-element-file-its-tag)), and the
  scripts' rules, LEVEE026 and LEVEE028 to LEVEE033, above. In Levee's Vite plugin, as Vite serves and `vite build` and
  `dotnet publish` bundle: the scripts' rules again, and a page's budget, LEVEE034, which only a bundle can measure.
- **At start:** Node.js present and new enough, pnpm (or corepack) when the web's packages are installed, the web's Vite
  project where it's looked for, and, outside Development,
  Vite's manifest with every file it links ([startup checks](reference/startup-checks.md#webs)); and no Development
  sign-in, on the web or the Host, outside Development ([startup checks](reference/startup-checks.md#security)).
- **In the browser:** a tag with no element, a morph with no extension and a page with more than one stream are said in
  the console. The class names a web's markup uses aren't checked against the theme yet
  ([open](decisions/web-design-system-class-check.md)), nor is the runtime tested in a browser by Levee's own tests
  ([open](decisions/web-browser-scenarios.md)).

## Your choice

- **The theme:** each web's `LeveeTheme`, and a role of the app's own in `Colors`.
- **The budget:** `levee({ scriptBudget: n })` in `vite.config.ts`, raised only for what has to run in the browser.
- **The prefix:** a web's elements' tags (`x-` by default, as its files name them; `<LeveeElementPrefix>` before its
  first).
- **The sign-in:** the authentication handler is the app's (a cookie, OpenID Connect saving its tokens), and so is the
  Host's (`JwtBearer`); `ForwardCredentials` forwards the access token the sign-in saved, and the platform makes the
  caller from it ([Signing in](#signing-in)). Development's stand-in is Levee's, and holds only there.
- **Where Vite runs, and how long it may take:** [`LeveeWebOptions`](reference/options.md#leveeweboptions).
- **The package manager:** pnpm, as Levee writes it; an app that commits npm's or yarn's lockfile instead is installed
  with that manager ([the decision](decisions/web-packages-are-one-pnpm-workspace.md)).
- **Another stack:** a web that renders with something else (React, Razor Pages) holds the `Web` role all the same, its
  references, packages and I/O; `Levee.Web`'s rules hold only a project that references it.

## Not here

- [A web with more than one Vite entry](decisions/web-one-script-and-one-stylesheet.md): one script and one
  stylesheet; a page's own script is an element, its own styles Tailwind's classes or `main.css`.
- [A web's element tags checked across every project that renders its markup](decisions/web-markup-checked-in-the-webs-own-razor.md):
  an element lives with the markup that shows it, in the web whose `ui/` builds it.
- [A default `display: block` for every element](decisions/web-element-display-default.md): say it on the tag, or in
  `main.css`.
