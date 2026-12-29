using System.Text.RegularExpressions;
using Levee.Web;
using Microsoft.Playwright;
using WebSample.Contracts;
using static Microsoft.Playwright.Assertions;

namespace Levee.Web.Tests.Browser;

/// <summary>
/// The sample web in Chromium, Firefox and WebKit, served over HTTP as it runs: the runtime's morph policy, its live page,
/// its 422 and focus, its view transitions, and what HTML does with no script, as a browser does them.
/// </summary>
[Collection(SampleWeb.Name)]
public sealed class BrowserTests(BuiltSample built, Browsers browsers)
{
    private Task<SamplePage> OpenAsync(string engine, BrowserPlatform? platform = null, Action<LeveeWebOptions>? options = null) =>
        SamplePage.OpenAsync(built, browsers, engine, platform, options);

    [Theory, MemberData(nameof(Browsers.Engines), MemberType = typeof(Browsers))]
    public async Task A_focused_button_whose_action_changes_takes_the_label_and_URL_a_click_and_a_push_bring(string engine)
    {
        await using var sample = await OpenAsync(engine);
        var page = sample.Page;
        var id = sample.Platform.First;
        await page.GotoAsync("/");
        var pin = page.Locator($"#notes button[hx-post='/notes/{id}/pin']");
        await Expect(pin).ToHaveTextAsync("Pin");
        await sample.Platform.Opened;

        await pin.FocusAsync();
        Assert.EndsWith($"/notes/{id}/pin", await PostedAsync(page, () => page.Keyboard.PressAsync("Enter")), StringComparison.Ordinal);
        var focused = page.Locator("#notes button:focus");
        await Expect(focused).ToHaveTextAsync("Unpin");
        await Expect(focused).ToHaveAttributeAsync("hx-post", $"/notes/{id}/unpin");

        await sample.Platform.ChangeElsewhereAsync(notes => notes[0] = notes[0] with { Pinned = false });
        await Expect(focused).ToHaveTextAsync("Pin");
        await Expect(focused).ToHaveAttributeAsync("hx-post", $"/notes/{id}/pin");

        await sample.Platform.ChangeElsewhereAsync(notes => notes[0] = notes[0] with { Pinned = true });
        await Expect(focused).ToHaveTextAsync("Unpin");
        // What it sends is the URL the push brought, not the one it was first bound to.
        Assert.EndsWith($"/notes/{id}/unpin", await PostedAsync(page, () => page.Keyboard.PressAsync("Enter")), StringComparison.Ordinal);
        await Expect(focused).ToHaveTextAsync("Pin");
        Assert.Empty(sample.Thrown);
        Assert.Empty(sample.Logged);
    }

    /// <summary>
    /// The morph matches a pushed row by its id: without one, a row inserted above is matched to the focused row's place, and
    /// the reader's focus lands on the new row's button.
    /// </summary>
    [Theory, MemberData(nameof(Browsers.Engines), MemberType = typeof(Browsers))]
    public async Task A_row_pushed_above_a_focused_rows_button_leaves_the_focus_on_that_rows_button(string engine)
    {
        await using var sample = await OpenAsync(engine);
        var page = sample.Page;
        var id = sample.Platform.First;
        await page.GotoAsync("/");
        var archive = page.Locator($"#notes button[hx-post='/notes/{id}/archive']");
        await Expect(archive).ToBeVisibleAsync();
        await sample.Platform.Opened;
        await archive.FocusAsync();

        await sample.Platform.ChangeElsewhereAsync(notes => notes.Insert(0, new NoteView(Guid.NewGuid(), "Written above it", DateTimeOffset.UtcNow)));

        await Expect(page.Locator("#notes > li")).ToHaveCountAsync(2);
        await Expect(page.Locator("#notes > li").First).ToContainTextAsync("Written above it");
        var focused = page.Locator("#notes button:focus");
        await Expect(focused).ToHaveAttributeAsync("hx-post", $"/notes/{id}/archive");
        await Expect(focused).ToHaveIdAsync($"note-{id}-archive");
        Assert.Empty(sample.Thrown);
        Assert.Empty(sample.Logged);
    }

    /// <summary>
    /// A tab's stream keeps the credential it opened with; the browser's sign-in changes in another tab. Asked who it is now,
    /// the browser says, and the stream for whoever it was before ends: nothing more is read or pushed for them, and the tab
    /// loads again as whoever is signed in.
    /// </summary>
    [Theory, MemberData(nameof(Browsers.Engines), MemberType = typeof(Browsers))]
    public async Task A_tab_whose_browser_signs_in_as_someone_else_stops_receiving_the_first_callers_updates(string engine)
    {
        var platform = new BrowserPlatform();
        await using var sample = await OpenAsync(engine, platform, o => o.LiveRecheck = TimeSpan.FromMilliseconds(300));
        var page = sample.Page;
        await page.GotoAsync("/sign-in/ada");
        await page.GotoAsync("/");
        await Expect(page.Locator("#notes > li")).ToHaveCountAsync(1);
        await platform.Opened;
        Assert.Equal(["ada"], platform.WatchedFor);

        var other = await page.Context.NewPageAsync();
        await other.GotoAsync("/sign-in/bea");
        var switched = platform.ListedFor.Count;
        await Until(() => platform.WatchedFor.Contains("bea"));
        await platform.ChangeElsewhereAsync(notes => notes.Add(new NoteView(Guid.NewGuid(), "Written for whoever is signed in", DateTimeOffset.UtcNow)));

        await Expect(page.Locator("#notes")).ToContainTextAsync("Written for whoever is signed in");
        Assert.Equal(["ada", "bea"], platform.WatchedFor);
        Assert.DoesNotContain("ada", platform.ListedFor.Skip(switched));
        Assert.Empty(sample.Thrown);
    }

    [Theory, MemberData(nameof(Browsers.Engines), MemberType = typeof(Browsers))]
    public async Task A_fragment_whose_platform_call_is_slow_is_shown_whole_once_it_answers(string engine)
    {
        await using var sample = await OpenAsync(engine, new BrowserPlatform { ListDelay = TimeSpan.FromSeconds(2) });
        var page = sample.Page;
        var region = page.Locator("[data-levee-region]");

        // A page with no first paint: sent at once, its stream fills the list once it's read.
        await page.GotoAsync("/later");
        await Expect(region).ToBeEmptyAsync();
        await Expect(region.Locator("> ul#notes > li")).ToHaveCountAsync(1);

        var fragment = (await region.InnerHTMLAsync()).Trim();
        Assert.StartsWith("<ul id=\"notes\"", fragment, StringComparison.Ordinal);
        Assert.EndsWith("</ul>", fragment, StringComparison.Ordinal);
        Assert.DoesNotContain("blazor-ssr", fragment, StringComparison.Ordinal);
        Assert.DoesNotContain(sample.Requests, r => r.StartsWith("GET /notes", StringComparison.Ordinal) && !r.StartsWith("GET /notes/live", StringComparison.Ordinal));
        await Expect(region).ToContainTextAsync("Ship it");
        await Expect(page.Locator("[data-failure]")).ToBeHiddenAsync();
        Assert.Empty(sample.Thrown);
        Assert.Empty(sample.Logged);
    }

    [Theory, MemberData(nameof(Browsers.Engines), MemberType = typeof(Browsers))]
    public async Task A_rendered_region_is_its_fragment_as_the_page_arrives_and_a_button_inside_morphs_it_with_no_fetch_of_its_own(string engine)
    {
        await using var sample = await OpenAsync(engine);
        var page = sample.Page;
        var region = page.Locator("#rendered");

        var arrived = await page.GotoAsync("/rendered");
        Assert.Contains("Ship it", await arrived!.TextAsync(), StringComparison.Ordinal);
        await Expect(region.Locator("> ul#notes > li")).ToHaveCountAsync(1);
        await region.Locator("> ul#notes > li").ClickAsync(new() { Position = new() { X = 8, Y = 8 } });

        Assert.EndsWith("/pin", await PostedAsync(page, () => region.Locator("button[hx-post$='/pin']").ClickAsync()), StringComparison.Ordinal);
        await Expect(region.Locator("> ul#notes button", new() { HasText = "Unpin" })).ToBeVisibleAsync();

        // Read with the page and again for the pin's answer; the region never asked for itself, on load or on either click.
        Assert.Equal(2, sample.Platform.Listed);
        Assert.DoesNotContain(sample.Requests, r => r.StartsWith("GET /notes", StringComparison.Ordinal));
        Assert.Single(sample.Requests, r => r.StartsWith("POST /notes/", StringComparison.Ordinal));
        Assert.Empty(sample.Thrown);
        Assert.Empty(sample.Logged);
    }

    [Theory, MemberData(nameof(Browsers.Engines), MemberType = typeof(Browsers))]
    public async Task A_rendered_region_is_refreshed_by_a_writes_answer_and_from_the_page_morphing_in_what_changed(string engine)
    {
        await using var sample = await OpenAsync(engine);
        var page = sample.Page;
        var region = page.Locator("#rendered");
        await page.GotoAsync("/rendered");
        var pin = $"note-{sample.Platform.First}-pin";
        await page.EvaluateAsync("id => { window.kept = document.getElementById(id); }", pin);
        await sample.Platform.ChangeElsewhereAsync(notes => notes.Add(new NoteView(Guid.NewGuid(), "Written in another tab", DateTimeOffset.UtcNow)));

        // A form outside the region, whose answer is the form again and names the region the pin changed.
        await page.Locator("#pin-first-submit").ClickAsync();

        await Expect(region.Locator("> ul#notes > li")).ToHaveCountAsync(2);
        await Expect(region.Locator($"#{pin}")).ToHaveTextAsync("Unpin");
        Assert.Single(sample.Requests, r => r == "GET /notes");
        await sample.Platform.ChangeElsewhereAsync(notes => notes.Add(new NoteView(Guid.NewGuid(), "And another", DateTimeOffset.UtcNow)));
        await region.Locator($"#{pin}").FocusAsync();

        // From the page: Levee's event, on anything inside the region.
        await page.EvaluateAsync("() => document.querySelector('#rendered li').dispatchEvent(new Event('levee:refresh', { bubbles: true }))");

        await Expect(region.Locator("> ul#notes > li")).ToHaveCountAsync(3);
        // Morphed: the row's button is the node it was, focused still.
        Assert.True(await page.EvaluateAsync<bool>("id => window.kept === document.getElementById(id) && document.activeElement === window.kept", pin));
        Assert.Equal(2, sample.Requests.Count(r => r == "GET /notes"));
        Assert.Empty(sample.Thrown);
        Assert.Empty(sample.Logged);
    }

    [Theory, MemberData(nameof(Browsers.Engines), MemberType = typeof(Browsers))]
    public async Task A_region_read_before_a_write_into_it_answered_ends_as_the_write_left_it(string engine)
    {
        await using var sample = await OpenAsync(engine);
        var page = sample.Page;
        var region = page.Locator("#rendered");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        // The first refresh reads the list before the pin, and arrives after its answer.
        await page.RouteAsync(url => new Uri(url).AbsolutePath == "/notes", async route =>
        {
            if (route.Request.Method != "GET" || Interlocked.Increment(ref reads) > 1)
            {
                await route.ContinueAsync();
                return;
            }
            var before = await route.FetchAsync();
            read.SetResult();
            await release.Task;
            await route.FulfillAsync(new() { Response = before });
        });
        await page.GotoAsync("/rendered");
        await page.EvaluateAsync("() => document.getElementById('rendered').dispatchEvent(new Event('levee:refresh'))");
        await read.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        await region.Locator("button[hx-post$='/pin']").ClickAsync();
        await Expect(region.Locator("button", new() { HasText = "Unpin" })).ToBeVisibleAsync();
        release.SetResult();

        await Until(() => Volatile.Read(ref reads) == 2);
        await Expect(region.Locator("button", new() { HasText = "Unpin" })).ToBeVisibleAsync();
        await page.WaitForTimeoutAsync(200);
        await Expect(region.Locator("button", new() { HasText = "Unpin" })).ToBeVisibleAsync();
        Assert.Empty(sample.Thrown);
        Assert.Empty(sample.Logged);
    }

    [Theory, MemberData(nameof(Browsers.Engines), MemberType = typeof(Browsers))]
    public async Task Two_writes_into_a_region_whose_answers_cross_leave_it_showing_both(string engine)
    {
        var platform = new BrowserPlatform();
        await using var sample = await OpenAsync(engine, platform);
        var page = sample.Page;
        var region = page.Locator("#rendered");
        var second = Guid.NewGuid();
        await platform.ChangeElsewhereAsync(notes => notes.Add(new NoteView(second, "Second", DateTimeOffset.UtcNow)));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pinned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // The first pin's answer, rendered before the second pin, arrives after the second's.
        await page.RouteAsync(url => new Uri(url).AbsolutePath == $"/notes/{platform.First}/pin", async route =>
        {
            var first = await route.FetchAsync();
            pinned.SetResult();
            await release.Task;
            await route.FulfillAsync(new() { Response = first });
        });
        await page.GotoAsync("/rendered");
        await Expect(region.Locator("> ul#notes > li")).ToHaveCountAsync(2);

        await region.Locator($"#note-{platform.First}-pin").ClickAsync();
        await pinned.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await region.Locator($"#note-{second}-pin").ClickAsync();
        await Expect(region.Locator($"#note-{second}-pin")).ToHaveTextAsync("Unpin");
        release.SetResult();

        await Until(() => sample.Requests.Contains("GET /notes"));
        await Expect(region.Locator($"#note-{platform.First}-pin")).ToHaveTextAsync("Unpin");
        await Expect(region.Locator($"#note-{second}-pin")).ToHaveTextAsync("Unpin");
        Assert.Empty(sample.Thrown);
        Assert.Empty(sample.Logged);
    }

    [Theory, MemberData(nameof(Browsers.Engines), MemberType = typeof(Browsers))]
    public async Task A_post_fragment_whose_platform_call_is_slow_answers_with_what_its_call_did(string engine)
    {
        await using var sample = await OpenAsync(engine, new BrowserPlatform { PinDelay = TimeSpan.FromSeconds(1) });
        var page = sample.Page;
        await page.GotoAsync("/");
        var answered = page.WaitForResponseAsync(r => r.Request.Method == "POST");

        await page.Locator("#notes button[hx-post$='/pin']").ClickAsync();

        Assert.Equal(200, (await answered).Status);
        await Expect(page.Locator("#notes button", new() { HasText = "Unpin" })).ToBeVisibleAsync();
        Assert.Empty(sample.Thrown);
        Assert.Empty(sample.Logged);
    }

    [Theory, MemberData(nameof(Browsers.Engines), MemberType = typeof(Browsers))]
    public async Task A_push_into_an_open_page_updates_it_with_no_fetch_of_its_own(string engine)
    {
        await using var sample = await OpenAsync(engine);
        var page = sample.Page;
        await page.AddInitScriptAsync("addEventListener('htmx:sseBeforeMessage', () => { window.pushed = (window.pushed ?? 0) + 1; });");
        await page.GotoAsync("/");
        await Expect(page.Locator("#notes > li")).ToHaveCountAsync(1);
        await sample.Platform.Opened;
        var before = sample.Requests.Count;
        // The stream reads the list as it follows: the page shows it already, so it's sent nothing.
        await Until(() => sample.Platform.Listed == 2);
        await page.WaitForTimeoutAsync(200);
        Assert.Equal(0, await page.EvaluateAsync<int>("() => window.pushed ?? 0"));

        await sample.Platform.ChangeElsewhereAsync(notes => notes.Add(new NoteView(Guid.NewGuid(), "Written in another tab", DateTimeOffset.UtcNow)));

        await Expect(page.Locator("#notes > li")).ToHaveCountAsync(2);
        await Expect(page.Locator("#notes")).ToContainTextAsync("Written in another tab");
        Assert.Empty(sample.Requests.Skip(before));
        Assert.Empty(sample.Thrown);
        Assert.Empty(sample.Logged);
    }

    [Theory, MemberData(nameof(Browsers.Engines), MemberType = typeof(Browsers))]
    public async Task A_write_between_the_pages_first_paint_and_its_streams_opening_shows_with_no_other_write(string engine)
    {
        var platform = new BrowserPlatform();
        platform.HoldStreams();
        await using var sample = await OpenAsync(engine, platform);
        var page = sample.Page;
        await page.GotoAsync("/");
        await Expect(page.Locator("#notes > li")).ToHaveCountAsync(1);
        await platform.Watching;
        var before = sample.Requests.Count;

        // Committed after the page rendered, before its subscription watches: no stream hears of it.
        await platform.ChangeElsewhereAsync(notes => notes.Add(new NoteView(Guid.NewGuid(), "Written as the stream opened", DateTimeOffset.UtcNow)));
        platform.ReleaseStreams();

        await Expect(page.Locator("#notes > li")).ToHaveCountAsync(2);
        await Expect(page.Locator("#notes")).ToContainTextAsync("Written as the stream opened");
        Assert.Empty(sample.Requests.Skip(before));
        Assert.Empty(sample.Thrown);
        Assert.Empty(sample.Logged);
    }

    [Theory, MemberData(nameof(Browsers.Engines), MemberType = typeof(Browsers))]
    public async Task A_form_refused_keeps_what_was_typed_and_focuses_the_invalid_field(string engine)
    {
        await using var sample = await OpenAsync(engine);
        var page = sample.Page;
        await page.GotoAsync("/");
        var typed = string.Join(' ', Enumerable.Repeat("much too long", 12));
        await page.Locator("#text").FillAsync(typed);

        var refused = page.WaitForResponseAsync(r => r.Request.Method == "POST" && new Uri(r.Url).AbsolutePath == "/notes");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();

        Assert.Equal(422, (await refused).Status);
        var field = page.Locator("#text");
        await Expect(field).ToHaveAttributeAsync("aria-invalid", "true");
        await Expect(field).ToBeFocusedAsync();
        await Expect(field).ToHaveValueAsync(typed);
        await Expect(page.Locator("#text-error")).ToHaveTextAsync("Keep it to 140 characters.");
        Assert.Empty(sample.Thrown);
        // The browser's own note of the refusal's status is all it logs.
        Assert.All(sample.Logged, line => Assert.Contains("422", line, StringComparison.Ordinal));
    }

    [Theory, MemberData(nameof(Browsers.Engines), MemberType = typeof(Browsers))]
    public async Task A_navigation_that_cuts_a_swaps_view_transition_short_is_no_page_error(string engine)
    {
        await using var sample = await OpenAsync(engine);
        var page = sample.Page;
        var id = sample.Platform.First;
        await page.GotoAsync("/");
        await Expect(page.Locator($"#notes button[hx-post='/notes/{id}/pin']")).ToBeVisibleAsync();
        // A boosted navigation started as the swap's transition starts, so the navigation's own transition skips it.
        await page.EvaluateAsync("""
            () => document.addEventListener('htmx:beforeTransition', () => document.querySelector('a[hx-boost]').click(), { once: true })
            """);

        var navigated = page.WaitForResponseAsync(r => r.Request.Method == "GET" && new Uri(r.Url).AbsolutePath == "/");
        await page.Locator($"#notes button[hx-post='/notes/{id}/pin']").ClickAsync();
        await navigated;

        await Expect(page.Locator("#notes button", new() { HasText = "Unpin" })).ToBeVisibleAsync();
        await page.WaitForTimeoutAsync(500);
        Assert.Empty(sample.Thrown);
        Assert.Empty(sample.Logged);
    }

    [Theory, MemberData(nameof(Browsers.Engines), MemberType = typeof(Browsers))]
    public async Task A_tab_changed_by_its_link_renders_the_page_again_where_the_reader_was(string engine)
    {
        await using var sample = await OpenAsync(engine);
        var page = sample.Page;
        await page.GotoAsync("/tabs");
        await Expect(page.Locator("#tall")).ToBeVisibleAsync();
        await page.Locator("#tab-billing").ScrollIntoViewIfNeededAsync();
        // Where the reader was is read as the click lands: Playwright scrolls the window itself between its tries at one.
        await page.EvaluateAsync("() => addEventListener('click', () => { window.clickedAt = scrollY; }, { capture: true, once: true })");

        var rendered = page.WaitForResponseAsync(r => r.Request.Method == "GET" && new Uri(r.Url).PathAndQuery == "/tabs?tab=billing");
        await page.Locator("#tab-billing").ClickAsync();
        await rendered;

        await Expect(page.Locator("#tab")).ToHaveTextAsync("Billing");
        // What's above the tabs is fetched again, the page shorter until it is: the window is held where it was meanwhile.
        await Expect(page.Locator("#tall")).ToBeAttachedAsync();
        await Expect(page.Locator("#tab-billing")).ToHaveAttributeAsync("aria-current", "page");
        await Expect(page).ToHaveURLAsync(new Regex("/tabs\\?tab=billing$"));
        await page.WaitForTimeoutAsync(300);
        var before = await page.EvaluateAsync<double>("() => window.clickedAt");
        Assert.True(before > 1000, $"The tabs weren't scrolled to: {before}.");
        Assert.Equal(before, await page.EvaluateAsync<double>("() => window.scrollY"));
        // Held only until the page's regions are in: the document takes its own height again.
        Assert.Equal("", await page.EvaluateAsync<string>("() => document.documentElement.style.minHeight"));

        // Both tabs clicked at once: the last clicked is the page shown and the address, and nothing is logged as failed.
        await page.Locator("#tab-summary").ClickAsync();
        await page.Locator("#tab-billing").ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex("/tabs\\?tab=billing$"));
        await Expect(page.Locator("#tab")).ToHaveTextAsync("Billing");
        await page.WaitForTimeoutAsync(300);
        Assert.Empty(sample.Thrown);
        Assert.Empty(sample.Logged);
    }

    [Theory, MemberData(nameof(Browsers.Engines), MemberType = typeof(Browsers))]
    public async Task A_menu_and_a_dialog_open_and_close_as_HTML_says_with_no_script(string engine)
    {
        await using var sample = await OpenAsync(engine);
        var page = sample.Page;
        await page.GotoAsync("/");
        var menu = page.Locator("#page-menu");
        var opens = page.GetByRole(AriaRole.Button, new() { Name = "Menu" });

        await opens.ClickAsync();
        await Expect(menu).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(menu).ToBeHiddenAsync();
        await opens.ClickAsync();
        await Expect(menu).ToBeVisibleAsync();
        await page.Locator("h1").ClickAsync();
        await Expect(menu).ToBeHiddenAsync();

        var about = page.Locator("#about");
        var shows = page.GetByRole(AriaRole.Button, new() { Name = "About" });
        await shows.ClickAsync();
        await Expect(about).ToBeVisibleAsync();
        Assert.True(await about.EvaluateAsync<bool>("dialog => dialog.matches(':modal')"));
        // closedby="any": a click outside it, on its backdrop, closes it; so does Escape, and its own button.
        var box = (await about.BoundingBoxAsync())!;
        await page.Mouse.ClickAsync(box.X + box.Width + 20, box.Y + box.Height + 20);
        await Expect(about).ToBeHiddenAsync();
        await shows.ClickAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(about).ToBeHiddenAsync();
        await shows.ClickAsync();
        await about.GetByRole(AriaRole.Button, new() { Name = "Close" }).ClickAsync();
        await Expect(about).ToBeHiddenAsync();
        Assert.Empty(sample.Thrown);
        Assert.Empty(sample.Logged);
    }

    /// <summary>
    /// A subscription its handler ended is done: what changed before it shows, and the page's stream stays closed, nothing
    /// shown. One that just stopped, as a platform going away stops it, is opened again.
    /// </summary>
    [Theory, MemberData(nameof(Browsers.Engines), MemberType = typeof(Browsers))]
    public async Task A_subscription_done_closes_the_pages_stream_for_good_and_one_that_stopped_is_opened_again(string engine)
    {
        await using var sample = await OpenAsync(engine, options: o => o.LiveRetry = TimeSpan.FromMilliseconds(100));
        var page = sample.Page;
        var id = sample.Platform.First;
        await page.GotoAsync("/");
        await Expect(page.Locator($"#note-{id}-pin")).ToBeVisibleAsync();
        await sample.Platform.Opened;

        await sample.Platform.ChangeElsewhereAsync(notes => notes[0] = notes[0] with { Pinned = true });
        await sample.Platform.CompleteAsync();
        await Expect(page.Locator($"#note-{id}-pin")).ToHaveTextAsync("Unpin");
        await page.WaitForTimeoutAsync(1000);

        Assert.Single(sample.Platform.WatchedFor);
        await Expect(page.Locator("levee-failure")).ToBeHiddenAsync();

        await page.ReloadAsync();
        await Until(() => sample.Platform.WatchedFor.Count == 2);
        await page.WaitForTimeoutAsync(200);
        sample.Platform.Close();
        await Until(() => sample.Platform.WatchedFor.Count == 3);
        Assert.Empty(sample.Thrown);
    }

    /// <summary>
    /// A page's resumable stream broken off, as a platform going away breaks it, opens again from the position the page last
    /// read: the platform is handed it and sends only what changed since, which the page shows as it stands, never loaded
    /// again. Where the platform can't bring that position forward, the pushed region is rendered as it is now.
    /// </summary>
    [Theory, MemberData(nameof(Browsers.Engines), MemberType = typeof(Browsers))]
    public async Task A_resumable_pages_stream_broken_off_resumes_from_its_position_and_one_not_brought_forward_renders_its_region_anew(string engine)
    {
        var platform = new BrowserPlatform { Resumable = true };
        await using var sample = await OpenAsync(engine, platform, o => o.LiveRetry = TimeSpan.FromMilliseconds(100));
        var page = sample.Page;
        var pin = page.Locator($"#note-{platform.First}-pin");
        await page.GotoAsync("/");
        await Expect(pin).ToHaveTextAsync("Pin");
        await platform.Opened;
        await platform.ChangeElsewhereAsync(notes => notes[0] = notes[0] with { Pinned = true });
        await Expect(pin).ToHaveTextAsync("Unpin");
        await page.EvaluateAsync("() => { window.kept = true; }");

        // Changed while no stream is open: only its resumption brings it.
        platform.HoldStreams();
        platform.Close();
        await Until(() => platform.OpenedFrom.Count == 2);
        await platform.ChangeElsewhereAsync(notes => notes[0] = notes[0] with { Pinned = false });
        platform.ReleaseStreams();
        await Expect(pin).ToHaveTextAsync("Pin");
        Assert.Equal(["", "P1"], platform.OpenedFrom);
        Assert.True(await page.EvaluateAsync<bool>("() => window.kept === true"));

        // A position it can't bring forward, changed meanwhile: the pushed region is rendered as it is now.
        platform.ForgetsPositions = true;
        platform.HoldStreams();
        platform.Close();
        await Until(() => platform.OpenedFrom.Count == 3);
        await platform.ChangeElsewhereAsync(notes => notes[0] = notes[0] with { Pinned = true });
        platform.ReleaseStreams();
        await Expect(pin).ToHaveTextAsync("Unpin");
        Assert.Equal(["", "P1", "P2"], platform.OpenedFrom);
        Assert.True(await page.EvaluateAsync<bool>("() => window.kept === true"));
        Assert.Empty(sample.Thrown);
    }

    public static TheoryData<string, bool> EnginesWithTransitions { get; } = new()
    {
        { "chromium", true }, { "chromium", false }, { "firefox", true }, { "firefox", false }, { "webkit", true }, { "webkit", false },
    };

    /// <summary>
    /// A dialog the reader opened inside a region a push morphs: the server renders it closed, and a morph that put that back
    /// would take its open away while it stays modal, invisible over an inert page. With view transitions or without.
    /// </summary>
    [Theory, MemberData(nameof(EnginesWithTransitions))]
    public async Task A_dialog_open_in_a_pushed_region_stays_open_through_the_push_and_closes_as_the_reader_closes_it(string engine, bool transitions)
    {
        await using var sample = await OpenAsync(engine, options: o => o.ViewTransitions = transitions);
        var page = sample.Page;
        var id = sample.Platform.First;
        await page.GotoAsync("/");
        var details = page.Locator($"#note-{id}-details");
        var shows = page.Locator($"#note-{id}-show");
        await Expect(shows).ToBeVisibleAsync();
        await sample.Platform.Opened;

        await shows.ClickAsync();
        await Expect(details).ToBeVisibleAsync();
        // Not pinned: that opens the row's nonmodal dialog over this one, and a browser sends Escape to the topmost.
        await sample.Platform.ChangeElsewhereAsync(notes => notes[0] = notes[0] with { Text = "Shipped" });

        await Expect(details).ToHaveTextAsync("Shipped");
        await Expect(details).ToBeVisibleAsync();
        Assert.True(await details.EvaluateAsync<bool>("dialog => dialog.open && dialog.matches(':modal')"));

        await page.Keyboard.PressAsync("Escape");
        await Expect(details).ToBeHiddenAsync();
        // Closed, it's no longer modal, and its open is the server's again: rendered closed, it stays closed.
        await sample.Platform.ChangeElsewhereAsync(notes => notes[0] = notes[0] with { Text = "Shipped again" });
        await Expect(details).ToHaveTextAsync("Shipped again");
        await Expect(details).ToBeHiddenAsync();
        await shows.ClickAsync();
        var box = (await details.BoundingBoxAsync())!;
        await page.Mouse.ClickAsync(box.X + box.Width + 20, box.Y + box.Height + 20);
        await Expect(details).ToBeHiddenAsync();
        Assert.False(await details.EvaluateAsync<bool>("dialog => dialog.open || dialog.matches(':modal')"));
        Assert.Empty(sample.Thrown);
        Assert.Empty(sample.Logged);
    }

    /// <summary>
    /// A dialog open in a row a push reorders: a move by insertBefore (where a browser has no moveBefore) would take it out of
    /// the top layer, and then its open would be the server's, but a morph moves the rows around the focused one, which a
    /// modal dialog holds.
    /// </summary>
    [Theory, MemberData(nameof(Browsers.Engines), MemberType = typeof(Browsers))]
    public async Task A_dialog_open_in_a_row_a_push_reorders_stays_open_and_modal(string engine)
    {
        await using var sample = await OpenAsync(engine);
        var page = sample.Page;
        await page.AddInitScriptAsync("delete Element.prototype.moveBefore;");
        var first = sample.Platform.First;
        var moved = Guid.NewGuid();
        await sample.Platform.ChangeElsewhereAsync(notes => notes.Insert(0, notes[0] with { Id = moved, Text = "Above" }));
        await page.GotoAsync("/");
        var details = page.Locator($"#note-{moved}-details");
        await Expect(page.Locator("#notes li")).ToHaveCountAsync(2);
        await sample.Platform.Opened;

        await page.Locator($"#note-{moved}-show").ClickAsync();
        await Expect(details).ToBeVisibleAsync();
        await sample.Platform.ChangeElsewhereAsync(notes => notes.Reverse());

        await Expect(page.Locator("#notes li").First).ToHaveIdAsync($"note-{first}");
        await Expect(details).ToBeVisibleAsync();
        Assert.True(await details.EvaluateAsync<bool>("dialog => dialog.open && dialog.matches(':modal')"));
        await page.Keyboard.PressAsync("Escape");
        await Expect(details).ToBeHiddenAsync();
        Assert.Empty(sample.Thrown);
        Assert.Empty(sample.Logged);
    }

    /// <summary>
    /// A nonmodal dialog's open is the server's, and so is a modal one's once the reader closed it: a push opens it and closes it
    /// as it renders it, morphing the same element each time.
    /// </summary>
    [Theory, MemberData(nameof(Browsers.Engines), MemberType = typeof(Browsers))]
    public async Task A_nonmodal_dialog_opens_and_closes_as_a_push_renders_it(string engine)
    {
        await using var sample = await OpenAsync(engine);
        var page = sample.Page;
        var id = sample.Platform.First;
        await page.GotoAsync("/");
        var pinned = page.Locator($"#note-{id}-pinned");
        await Expect(pinned).ToBeAttachedAsync();
        await Expect(pinned).ToBeHiddenAsync();
        await sample.Platform.Opened;
        await pinned.EvaluateAsync("dialog => { dialog.rendered = 'first'; dialog.showModal(); }");
        // Closed by the reader, it's no longer modal, and its open is the server's again.
        await page.Keyboard.PressAsync("Escape");
        await Expect(pinned).ToBeHiddenAsync();

        await sample.Platform.ChangeElsewhereAsync(notes => notes[0] = notes[0] with { Pinned = true });
        await Expect(pinned).ToBeVisibleAsync();
        Assert.True(await pinned.EvaluateAsync<bool>("dialog => dialog.open && !dialog.matches(':modal') && dialog.rendered === 'first'"));

        await sample.Platform.ChangeElsewhereAsync(notes => notes[0] = notes[0] with { Pinned = false });
        await Expect(pinned).ToBeHiddenAsync();
        Assert.True(await pinned.EvaluateAsync<bool>("dialog => !dialog.open && dialog.rendered === 'first'"));
        Assert.Empty(sample.Thrown);
        Assert.Empty(sample.Logged);
    }

    /// <summary>How a view transition ended: 'finished', 'skipped: AbortError' and the like, or 'none' where none ran.</summary>
    private const string Ended = "t => t ? t.ready.then(() => t.finished).then(() => 'finished', e => `skipped: ${e?.name}`) : Promise.resolve('none')";

    [Theory]
    [InlineData("chromium")]
    [InlineData("webkit")]
    public async Task A_navigation_between_pages_and_a_boosted_one_each_run_their_view_transition_to_the_end(string engine)
    {
        await using var sample = await OpenAsync(engine);
        var page = sample.Page;
        // What the page a navigation arrives at does with the transition the page it left started.
        await page.AddInitScriptAsync($"addEventListener('pagereveal', e => {{ window.revealed = ({Ended})(e.viewTransition); }}, {{ once: true }});");
        await page.GotoAsync("/");
        await Expect(page.Locator("#notes > li")).ToHaveCountAsync(1);
        var opens = page.GetByRole(AriaRole.Button, new() { Name = "Menu" });

        await opens.ClickAsync();
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        page.Load += (_, _) => arrived.TrySetResult();
        await page.Locator("#page-again").ClickAsync();
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal("finished", await page.EvaluateAsync<string>("""
            () => new Promise(heard => { const revealed = () => window.revealed ? heard(window.revealed) : setTimeout(revealed, 20); revealed(); })
            """));

        await Expect(page.Locator("#notes > li")).ToHaveCountAsync(1);
        await page.EvaluateAsync($$"""
            () => {
              const start = document.startViewTransition;
              window.boosted = new Promise(heard => {
                document.startViewTransition = function (...args) {
                  const transition = start.apply(this, args);
                  ({{Ended}})(transition).then(heard);
                  return transition;
                };
              });
            }
            """);
        await opens.ClickAsync();
        await page.Locator("#page-menu a[hx-boost]").ClickAsync();
        Assert.Equal("finished", await page.EvaluateAsync<string>("() => window.boosted"));
        Assert.Empty(sample.Thrown);
        // WebKit's own note of a link the pointer rested on, prefetched only over HTTPS, is all it logs.
        Assert.All(sample.Logged, line => Assert.StartsWith("Prefetch request denied: URL must be secure", line, StringComparison.Ordinal));
    }

    private static async Task Until(Func<bool> done)
    {
        for (var waited = 0; !done(); waited += 20)
        {
            Assert.True(waited < 10_000, "It didn't come.");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>The URL `act` made the page post to.</summary>
    private static async Task<string> PostedAsync(IPage page, Func<Task> act)
    {
        var posted = page.WaitForRequestAsync(r => r.Method == "POST");
        await act();
        return (await posted).Url;
    }
}
