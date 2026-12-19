using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Levee.Client;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Web.Tests;

/// <summary>
/// The sample web (tests/Fixtures/Levee.Web.Sample), its Vite build made by Levee.Web's MSBuild target, once for these tests: pnpm
/// install --frozen-lockfile, then vite build with levee() and Tailwind, into wwwroot/dist.
/// </summary>
public sealed class BuiltSample : IAsyncLifetime
{
    public string? Skipped { get; private set; }

    public string Output { get; private set; } = "";

    public async ValueTask InitializeAsync()
    {
        if (NodeRun.PnpmMissing is { } why)
        {
            Skipped = $"The sample web's Vite build needs Node.js and pnpm: {why}.";
            return;
        }
        var (exit, output) = await NodeRun.RunAsync("dotnet",
            ["msbuild", Repo.Path("tests", "Fixtures", "Levee.Web.Sample", "Levee.Web.Sample.csproj"), "-t:LeveeWebBuildUi", "-nologo", "-v:m"], Repo.Root, CancellationToken.None);
        Output = output;
        Assert.True(exit == 0, output);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>The tests of the sample web, its build made once for all of them, and the browsers that open it.</summary>
[CollectionDefinition(Name)]
public sealed class SampleWeb : ICollectionFixture<BuiltSample>, ICollectionFixture<Browser.Browsers>
{
    public const string Name = "The sample web";
}

[Collection(SampleWeb.Name)]
public sealed partial class SampleWebTests(BuiltSample built)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Notes = """[{"id":"5f0c3f4e-58b4-4e2c-9e8a-2f6f9c1b8a10","text":"Ship it","createdAt":"2026-11-29T09:00:00Z","version":1}]""";

    private (WebApplicationFactory<Program> Factory, FakePlatform Platform) Web(string environment = "Production", Action<LeveeWebOptions>? options = null)
    {
        if (built.Skipped is { } why)
        {
            Assert.Skip(why);
        }
        var platform = new FakePlatform(_ => FakePlatform.Json(Notes));
        return (Factory(platform, environment, options), platform);
    }

    private WebApplicationFactory<Program> Factory(FakePlatform platform, string environment = "Production", Action<LeveeWebOptions>? options = null)
    {
        if (built.Skipped is { } why)
        {
            Assert.Skip(why);
        }
        return new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
        {
            web.UseEnvironment(environment);
            web.ConfigureTestServices(services =>
            {
                services.AddHttpClient(nameof(LeveeClient)).ConfigurePrimaryHttpMessageHandler(() => platform);
                if (options is not null)
                {
                    services.Configure(options);
                }
            });
        });
    }

    [Fact]
    public async Task A_page_links_the_builds_entries_from_the_manifest_its_styles_in_the_head()
    {
        var (factory, _) = Web();
        await using var _ = factory;
        var page = await factory.CreateClient().GetStringAsync("/", Ct);

        var head = page[..page.IndexOf("</head>", StringComparison.Ordinal)];
        Assert.Matches(@"<style>:root\{--theme-color-background:#ffffff;", head);
        Assert.Matches(@"<link rel=""stylesheet"" href=""/dist/assets/main-[\w-]+\.css"" />", head);
        Assert.Matches(@"<script type=""module"" src=""/dist/assets/main-[\w-]+\.js""></script>", head);
        Assert.Matches(@"<meta name=""levee-antiforgery"" content=""[^""]+"" data-header=""RequestVerificationToken"" data-base=""/"" />", head);
        // An element's chunk loads when its tag shows, never with the page.
        Assert.DoesNotContain("x-hello", head, StringComparison.Ordinal);
        Assert.Contains("<x-hello", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_page_prefetches_its_same_origin_links_on_hover_but_those_marked_or_htmx_sends_and_animates_its_swaps()
    {
        var (factory, _) = Web();
        await using var _ = factory;
        var page = await factory.CreateClient().GetStringAsync("/", Ct);

        var head = page[..page.IndexOf("</head>", StringComparison.Ordinal)];
        var rules = JsonDocument.Parse(Regex.Match(head, """<script type="speculationrules">(.+?)</script>""").Groups[1].Value).RootElement;
        var prefetch = Assert.Single(rules.GetProperty("prefetch").EnumerateArray());
        Assert.Equal("moderate", prefetch.GetProperty("eagerness").GetString());
        var where = prefetch.GetProperty("where").GetProperty("and");
        Assert.Equal("/*", where[0].GetProperty("href_matches").GetString());
        var excluded = where[1].GetProperty("not").GetProperty("selector_matches").GetString()!;
        foreach (var never in new[] { "[data-no-prefetch]", "[data-no-prefetch] *", "[hx-post]", "[hx-delete]", "[hx-boost=true] a" })
        {
            Assert.Contains(never, excluded, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("levee-view-transitions", head, StringComparison.Ordinal);
        // The opt-in a navigation's transition needs on the page it arrives at, first in the head: never a stylesheet's, which
        // may not have loaded by the page's first render.
        Assert.StartsWith("<style>@media (prefers-reduced-motion:no-preference){@view-transition{navigation:auto}}</style><meta name=\"levee-antiforgery\"",
            head[head.IndexOf("<style>@media", StringComparison.Ordinal)..], StringComparison.Ordinal);
        Assert.True(head.IndexOf("@view-transition", StringComparison.Ordinal) < head.IndexOf("<link rel=\"stylesheet\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_web_that_turns_prefetch_and_view_transitions_off_says_so_in_the_head()
    {
        var (factory, _) = Web(options: o =>
        {
            o.Prefetch = Prefetch.None;
            o.ViewTransitions = false;
        });
        await using var _ = factory;
        var page = await factory.CreateClient().GetStringAsync("/", Ct);

        var head = page[..page.IndexOf("</head>", StringComparison.Ordinal)];
        Assert.DoesNotContain("speculationrules", head, StringComparison.Ordinal);
        Assert.Contains("""<meta name="levee-view-transitions" content="off" />""", head, StringComparison.Ordinal);
        Assert.DoesNotContain("@view-transition", head, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Eager_prefetch_is_said_as_speculation_rules_say_it()
    {
        var (factory, _) = Web(options: o => o.Prefetch = Prefetch.Eager);
        await using var _ = factory;

        var page = await factory.CreateClient().GetStringAsync("/", Ct);

        Assert.Contains("\"eagerness\":\"eager\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_builds_hashed_assets_are_served_cached_for_good()
    {
        var (factory, _) = Web();
        await using var _ = factory;
        var client = factory.CreateClient();
        var page = await client.GetStringAsync("/", Ct);
        var script = Regex.Match(page, @"src=""(/dist/assets/main-[\w-]+\.js)""").Groups[1].Value;

        using var asset = await client.GetAsync(script, Ct);

        Assert.Equal(HttpStatusCode.OK, asset.StatusCode);
        Assert.Contains("immutable", asset.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/dist/.vite/manifest.json", Ct)).StatusCode);
    }

    [Fact]
    public async Task The_live_list_follows_its_pages_one_stream_morphing_in_what_it_pushes_inside_the_element_that_fetched_it()
    {
        var (factory, platform) = Web();
        await using var _ = factory;

        var page = await factory.CreateClient().GetStringAsync("/", Ct);
        var later = await factory.CreateClient().GetStringAsync("/later", Ct);

        // No sse-* written by hand: <HxLive> opens the stream, saying what the list it painted loaded, and the region swaps the
        // event it names, morphing its children only.
        Assert.Matches("""<div hx-ext="sse" sse-connect="/notes/live\?levee-seen=notes%3A[\w-]{22}"><div sse-swap="notes" hx-swap="morph:innerHTML" hx-ext="morph" data-levee-region>\s*<ul id="notes" """,
            page);
        // With no first paint, the stream fills it as it opens: it fetches nothing of its own.
        Assert.Contains("""<div hx-ext="sse" sse-connect="/notes/live"><div sse-swap="notes" hx-swap="morph:innerHTML" hx-ext="morph" data-levee-region></div></div>""",
            later, StringComparison.Ordinal);
        Assert.Equal(["/ops/notes.list"], platform.Sent.Select(r => r.RequestUri!.AbsolutePath));
    }

    /// <summary>The stream's URL as the page wrote it.</summary>
    private static string StreamOf(string page) => WebUtility.HtmlDecode(Regex.Match(page, "sse-connect=\"([^\"]+)\"").Groups[1].Value);

    private const string Note = """data: {"id":"5f0c3f4e-58b4-4e2c-9e8a-2f6f9c1b8a10","text":"Ship it","createdAt":"2026-11-29T09:00:00Z"}""" + "\n\n";

    private const string Following = "event: following\ndata:\n\n";

    private FakePlatform Streaming(string events) =>
        new(request => request.RequestUri!.AbsolutePath.EndsWith("/events", StringComparison.Ordinal) ? FakePlatform.Events(events) : FakePlatform.Json(Notes));

    [Fact]
    public async Task Opening_a_live_page_pushes_nothing_when_nothing_changed_since_its_first_paint()
    {
        var platform = Streaming(Note + Note + Following);
        await using var factory = Factory(platform);
        var page = await factory.CreateClient().GetStringAsync("/", Ct);

        var stream = await factory.CreateClient().GetStringAsync(StreamOf(page), Ct);

        Assert.DoesNotContain("event: notes", stream, StringComparison.Ordinal);
        // The page's list, then the stream's: what it opened with skipped, the list read once as it follows.
        Assert.Equal(["/ops/notes.list", "/ops/notes.watch/events", "/ops/notes.list"], platform.Sent.Select(r => r.RequestUri!.AbsolutePath));
    }

    [Fact]
    public async Task A_write_between_a_pages_first_paint_and_its_streams_opening_is_pushed_as_it_opens()
    {
        var written = false;
        var platform = new FakePlatform(request => request.RequestUri!.AbsolutePath.EndsWith("/events", StringComparison.Ordinal)
            ? FakePlatform.Events(Note + Following)
            : FakePlatform.Json(written ? WrittenSince : Notes));
        await using var factory = Factory(platform);
        var page = await factory.CreateClient().GetStringAsync("/", Ct);

        written = true;
        var stream = await factory.CreateClient().GetStringAsync(StreamOf(page), Ct);

        var pushed = Assert.Single(Regex.Matches(stream, @"event: notes\ndata: (.*)\n"));
        Assert.Contains("Written since", pushed.Groups[1].Value, StringComparison.Ordinal);
    }

    private const string WrittenSince = """[{"id":"5f0c3f4e-58b4-4e2c-9e8a-2f6f9c1b8a10","text":"Ship it","createdAt":"2026-11-29T09:00:00Z","version":1},{"id":"9a2e0c1b-58b4-4e2c-9e8a-2f6f9c1b8a10","text":"Written since","createdAt":"2026-11-29T09:05:00Z","version":1}]""";

    [Fact]
    public async Task A_page_with_no_first_paint_is_filled_by_its_stream_as_it_follows()
    {
        var platform = Streaming(Note + Following);
        await using var factory = Factory(platform);
        var page = await factory.CreateClient().GetStringAsync("/later", Ct);

        var stream = await factory.CreateClient().GetStringAsync(StreamOf(page), Ct);

        Assert.StartsWith("<ul id=\"notes\"", Assert.Single(Regex.Matches(stream, @"event: notes\ndata: (.*)\n")).Groups[1].Value, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_change_pushes_the_list_rendered_as_the_pages_caller_once_for_a_burst_with_no_fetch_of_the_browsers()
    {
        var platform = Streaming(Note + Following + Note + Note + Note);
        await using var factory = Factory(platform);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/notes/live");
        request.Headers.Authorization = new("Bearer", "ada");

        using var response = await factory.CreateClient().SendAsync(request, Ct);
        var stream = await response.Content.ReadAsStringAsync(Ct);

        var pushed = Regex.Matches(stream, @"event: notes\ndata: (.*)\n");
        Assert.Single(pushed);
        Assert.StartsWith("<ul id=\"notes\"", pushed[0].Groups[1].Value, StringComparison.Ordinal);
        Assert.Contains("Ship it", stream, StringComparison.Ordinal);
        Assert.Equal(["/ops/notes.watch/events", "/ops/notes.list"], platform.Sent.Select(r => r.RequestUri!.AbsolutePath));
        // As the page's caller: the list is sent from the stream's own request.
        Assert.Equal("/notes/live", JsonDocument.Parse(platform.Sent[1].Headers.GetValues("Levee-Ui").Single()).RootElement.GetProperty("route").GetString());
    }

    [Fact]
    public async Task A_page_that_follows_by_signals_is_signalled_once_for_a_burst_and_fetches_itself()
    {
        var platform = Streaming(Note + Following + Note + Note);
        await using var factory = Factory(platform);

        var stream = await factory.CreateClient().GetStringAsync("/notes/signals", Ct);

        Assert.Single(Regex.Matches(stream, "event: notes\ndata: notes\n"));
        Assert.Equal(["/ops/notes.watch/events"], platform.Sent.Select(r => r.RequestUri!.AbsolutePath));
    }

    [Fact]
    public void The_build_types_the_webs_events_for_its_elements()
    {
        var declarations = File.ReadAllText(Repo.Path("tests", "Fixtures", "Levee.Web.Sample", "ui", ".levee", "events.d.ts"));

        Assert.Contains("""'note-saved': CustomEvent<{ readonly text: string; readonly words: number; readonly tags: readonly string[]; readonly by: { readonly name: string; readonly member: boolean } | null }>;""",
            declarations, StringComparison.Ordinal);
        Assert.Contains("interface HTMLElementEventMap extends LeveeWebEvents {}", declarations, StringComparison.Ordinal);
        Assert.Contains("interface DocumentEventMap extends LeveeWebEvents {}", declarations, StringComparison.Ordinal);
    }

    [Fact]
    public void The_build_types_the_webs_elements_by_their_files()
    {
        var declarations = File.ReadAllText(Repo.Path("tests", "Fixtures", "Levee.Web.Sample", "ui", ".levee", "elements.d.ts"));

        Assert.Contains("    'x-hello': InstanceType<typeof import('../src/elements/x-hello').default>;\n", declarations, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_fragment_is_the_component_alone_and_its_platform_call_says_the_page_and_element_it_came_from()
    {
        var (factory, platform) = Web();
        await using var _ = factory;
        using var request = new HttpRequestMessage(HttpMethod.Get, "/notes");
        request.Headers.Add("HX-Request", "true");
        request.Headers.Add("HX-Trigger", "notes");

        using var response = await factory.CreateClient().SendAsync(request, Ct);
        var fragment = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("<ul id=\"notes\"", fragment.Trim(), StringComparison.Ordinal);
        Assert.Contains("Ship it", fragment, StringComparison.Ordinal);
        Assert.DoesNotContain("<html", fragment, StringComparison.Ordinal);
        var call = Assert.Single(platform.Sent);
        Assert.Equal("/ops/notes.list", call.RequestUri!.AbsolutePath);
        var ui = JsonDocument.Parse(call.Headers.GetValues("Levee-Ui").Single()).RootElement;
        Assert.Equal("/notes", ui.GetProperty("route").GetString());
        Assert.Equal("notes", ui.GetProperty("trigger_id").GetString());
        Assert.Equal("Levee.Web.Sample", ui.GetProperty("web").GetString());
    }

    [Fact]
    public async Task A_form_posts_to_its_fragment_and_is_answered_in_its_own_place()
    {
        var (factory, _) = Web();
        await using var _ = factory;

        var page = await factory.CreateClient().GetStringAsync("/", Ct);

        Assert.Equal("""<form id="note-form" class="flex flex-col gap-2" hx-post="/notes" hx-target="this" hx-swap="outerHTML" method="post" action="/notes">""", Regex.Match(page, "<form[^>]*>").Value);
    }

    [Fact]
    public async Task A_button_posts_its_one_thing_and_morphs_the_region_its_in_with_what_it_is_after()
    {
        var archived = false;
        var platform = new FakePlatform(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/ops/notes.archive")
            {
                archived = true;
                return FakePlatform.Json("{}");
            }
            return FakePlatform.Json(archived ? "[]" : Notes);
        });
        await using var factory = Factory(platform);
        var client = factory.CreateClient();
        var token = await TokenAsync(client);
        using var list = new HttpRequestMessage(HttpMethod.Get, "/notes");
        list.Headers.Add("HX-Request", "true");

        var button = await (await client.SendAsync(list, Ct)).Content.ReadAsStringAsync(Ct);
        using var archive = new HttpRequestMessage(HttpMethod.Post, "/notes/5f0c3f4e-58b4-4e2c-9e8a-2f6f9c1b8a10/archive");
        archive.Headers.Add("HX-Request", "true");
        archive.Headers.Add("RequestVerificationToken", token);
        using var response = await client.SendAsync(archive, Ct);
        var after = await response.Content.ReadAsStringAsync(Ct);

        Assert.Contains("""<button type="button" id="note-5f0c3f4e-58b4-4e2c-9e8a-2f6f9c1b8a10-archive" class="text-sm text-muted-foreground" hx-post="/notes/5f0c3f4e-58b4-4e2c-9e8a-2f6f9c1b8a10/archive" """
            + """hx-target="closest [data-levee-region]" hx-swap="morph:innerHTML" hx-ext="morph" hx-confirm="Archive this note?">Archive</button>""", button, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("<ul id=\"notes\"", after.Trim(), StringComparison.Ordinal);
        Assert.DoesNotContain("Ship it", after, StringComparison.Ordinal);
        Assert.Equal(["/ops/notes.list", "/ops/notes.archive", "/ops/notes.list"], platform.Sent.Select(r => r.RequestUri!.AbsolutePath));
    }

    [Fact]
    public async Task A_fragment_whose_operation_fails_is_answered_as_the_failure_htmx_shows()
    {
        await using var factory = Factory(new FakePlatform(_ => FakePlatform.Refused(Error.Forbidden("notes.hidden", "Not yours to see."))));
        using var request = new HttpRequestMessage(HttpMethod.Get, "/notes");
        request.Headers.Add("HX-Request", "true");

        using var response = await factory.CreateClient().SendAsync(request, Ct);
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("notes.hidden", problem.GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_rendered_regions_page_holds_its_fragment_read_once_as_the_pages_caller_and_fetches_it_only_when_its_refreshed()
    {
        var (factory, platform) = Web();
        await using var _ = factory;
        var client = factory.CreateClient();
        await client.GetStringAsync("/sign-in/ada", Ct);

        var page = await client.GetStringAsync("/rendered", Ct);

        // Fetched again only on Levee's event, which no click is.
        Assert.Contains("""<div id="rendered" hx-get="/notes" hx-trigger="levee:refresh consume" hx-swap="morph:innerHTML" hx-ext="morph" data-levee-region><ul id="notes" """,
            page, StringComparison.Ordinal);
        Assert.Contains("Ship it", page, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(page, "hx-get="));
        var read = Assert.Single(platform.Sent);
        Assert.Equal("/ops/notes.list", read.RequestUri!.AbsolutePath);
        Assert.Equal("ada", read.Headers.Authorization?.Parameter);
    }

    [Fact]
    public async Task A_rendered_region_whose_read_fails_answers_its_page_as_the_failure_it_is()
    {
        await using var factory = Factory(new FakePlatform(_ => FakePlatform.Refused(Error.Forbidden("notes.hidden", "Not yours to see."))));
        var client = factory.CreateClient();
        using var boosted = new HttpRequestMessage(HttpMethod.Get, "/rendered");
        boosted.Headers.Add("HX-Request", "true");

        using var navigated = await client.GetAsync("/rendered", Ct);
        using var swapped = await client.SendAsync(boosted, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, navigated.StatusCode);
        Assert.DoesNotContain("<main", await navigated.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, swapped.StatusCode);
        Assert.Equal("application/problem+json", swapped.Content.Headers.ContentType?.MediaType);
        Assert.Equal("notes.hidden", JsonDocument.Parse(await swapped.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_route_value_that_isnt_its_parameters_type_is_no_fragment()
    {
        var (factory, platform) = Web();
        await using var _ = factory;
        var client = factory.CreateClient();
        using var archive = new HttpRequestMessage(HttpMethod.Post, "/notes/not-a-guid/archive");
        archive.Headers.Add("RequestVerificationToken", await TokenAsync(client));

        using var response = await client.SendAsync(archive, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain(platform.Sent, r => r.RequestUri!.AbsolutePath == "/ops/notes.archive");
    }

    [Fact]
    public async Task A_form_refused_is_answered_422_as_the_form_again_with_its_error()
    {
        var (factory, _) = Web();
        await using var _ = factory;
        var client = factory.CreateClient();
        var token = await TokenAsync(client);

        using var response = await client.SendAsync(Post("", token), Ct);
        var form = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.StartsWith("<form id=\"note-form\"", form.Trim(), StringComparison.Ordinal);
        Assert.Contains("Write something first.", form, StringComparison.Ordinal);
        Assert.Contains("aria-invalid=\"true\"", form, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_post_without_the_pages_token_is_refused_and_with_it_goes_through()
    {
        var (factory, _) = Web();
        await using var _ = factory;
        var client = factory.CreateClient();
        var token = await TokenAsync(client);

        using var forged = await client.SendAsync(Post("hi", token: null), Ct);
        using var plain = await client.SendAsync(Post("hi", token: null, htmx: false), Ct);
        using var sent = await client.SendAsync(Post("hi", token), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.Equal("antiforgery.invalid", JsonDocument.Parse(await forged.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("code").GetString());
        // A whole page's refusal is its status alone, for the app's status pages to render.
        Assert.Equal(HttpStatusCode.BadRequest, plain.StatusCode);
        Assert.Empty(await plain.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        var triggers = JsonDocument.Parse(sent.Headers.GetValues("HX-Trigger").Single()).RootElement;
        Assert.Equal("Saved.", triggers.GetProperty("levee:toast").GetProperty("message").GetString());
        Assert.Equal("""{"text":"hi","words":1,"tags":["sample"],"by":null}""", triggers.GetProperty("note-saved").GetRawText());
    }

    [Fact]
    public async Task In_development_a_page_links_vite_on_the_hosts_own_origin_and_a_test_server_starts_none()
    {
        var (factory, _) = Web("Development");
        await using var _ = factory;

        var page = await factory.CreateClient().GetStringAsync("/", Ct);

        Assert.Contains("<link rel=\"stylesheet\" href=\"/_vite/src/main.css\" />", page, StringComparison.Ordinal);
        Assert.Contains("<script type=\"module\" src=\"/_vite/@vite/client\"></script>", page, StringComparison.Ordinal);
        Assert.Contains("<script type=\"module\" src=\"/_vite/src/main.ts\"></script>", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_webs_scripts_typecheck_against_the_runtime_its_build_copied_in()
    {
        if (built.Skipped is { } why)
        {
            Assert.Skip(why);
        }

        var (exit, output) = await NodeRun.RunAsync("node", ["node_modules/typescript/bin/tsc", "--noEmit", "-p", "tsconfig.json"],
            Repo.Path("tests", "Fixtures", "Levee.Web.Sample", "ui"), Ct);

        Assert.True(exit == 0, output);
    }

    // From a page that asks the platform nothing as it renders.
    private static async Task<string> TokenAsync(HttpClient client) =>
        Regex.Match(await client.GetStringAsync("/later", Ct), @"name=""levee-antiforgery"" content=""([^""]+)""").Groups[1].Value;

    private static HttpRequestMessage Post(string text, string? token, bool htmx = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/notes") { Content = new FormUrlEncodedContent([new("text", text)]) };
        if (htmx)
        {
            request.Headers.Add("HX-Request", "true");
        }
        if (token is not null)
        {
            request.Headers.Add("RequestVerificationToken", token);
        }
        return request;
    }
}
