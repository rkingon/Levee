using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Web;
using Levee.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

/// <summary>
/// The guarantee of a guest's sign-in, as docs/decisions/a-guest-kept-when-its-sign-in-is-refused.md states it, held under
/// generated schedules: one browser, two tabs, guest forms, presentations, sign-ins (the web's, the provider's alone, a guest's
/// start), sign-outs and guest writes interleaved at random, exactly one fault per run (a response lost, or delivered late
/// past other steps; the merge's answer lost; a form's guest made late), against the real web and Host. Each run is seeded:
/// its log, in the failure, replays it (<c>LEVEE_GUEST_MODEL_SEED</c>).
/// </summary>
public sealed partial class IdentityHostTests
{
    private const int ModelRuns = 10;

    public static TheoryData<int> ModelSeeds()
    {
        var seeds = new TheoryData<int> { 1, 2, 3, 4, 5, 6 };
        if (int.TryParse(Environment.GetEnvironmentVariable("LEVEE_GUEST_MODEL_SEED"), out var replay))
        {
            seeds = [-replay];
        }
        return seeds;
    }

    /// <param name="block">A block of <see cref="ModelRuns"/> runs on one Host and web; negative, the one run it names.</param>
    [Theory]
    [MemberData(nameof(ModelSeeds))]
    public async Task A_guests_work_moves_once_to_whoever_proved_at_its_authorization_or_stays_its_own_under_any_one_fault_and_two_tabs(int block)
    {
        var db = await DatabaseAsync();
        // One visitor's address and its people's mailboxes across every run: no quota of theirs is what a run is about.
        await using var host = await HostAsync(db, m =>
        {
            MovesNotes(m);
            (m.GuestsPerAddressPerHour, m.CodesPerAddressPerHour, m.CodesPerClientPerHour) = (100_000, 100_000, 100_000);
        });
        var faults = new ModelFaults();
        using var platform = host.GetTestServer().CreateClient();
        platform.BaseAddress = new Uri("https://localhost/");
        var (web, _) = await WebAsync(host, recheck: TimeSpan.FromMinutes(5), client: "funnel", backchannel: inner => new ModelBackchannel(inner, faults),
            map: w => MapModel(w, platform));
        await using var _web = web;
        var fired = 0;
        foreach (var seed in block < 0 ? [-block] : Enumerable.Range(block * 1000, ModelRuns))
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            stop.CancelAfter(TimeSpan.FromSeconds(60));
            using var model = new GuestModel(seed, host, web, db, faults, stop.Token);
            await model.RunAsync();
            fired += model.Fired ? 1 : 0;
        }
        // Runs whose fault was never reached prove only the fault-free schedule: most must have had theirs.
        Assert.True(block < 0 || fired * 2 >= ModelRuns, $"Only {fired} of {ModelRuns} runs had their fault.");
    }

    private static void MapModel(WebApplication web, HttpClient platform)
    {
        web.MapPost("/note", (Func<HttpContext, Task<IResult>>)(http => NoteAsync(http, platform)));
        // Who the browser is, as the web's session holds it: the kind of caller and the subject.
        web.MapGet("/whoami", (HttpContext http) => Results.Text($"{http.User.LeveeCaller()?.ToString() ?? "no one"}:{http.User.FindFirst(LeveeClaims.Subject)?.Value}"));
    }

    /// <summary>A form's write, as a funnel makes it: its visitor a guest if no one, the note under the form's key, in the guest's partition.</summary>
    private static async Task<IResult> NoteAsync(HttpContext http, HttpClient platform)
    {
        var started = await http.SignInAsGuestAsync(http.RequestAborted);
        if (!started.IsSuccess)
        {
            return LeveeResults.Failure(started.Error!);
        }
        if (started.Value != Caller.Guest)
        {
            return Results.Text("person");
        }
        var token = await http.GetTokenAsync("access_token");
        var guest = http.User.FindFirst(LeveeClaims.Subject)!.Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, "ops/notes.create")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { id = Guid.Parse(http.Request.Headers["Idempotency-Key"]!), tenant = guest, text = "kept" }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var wrote = await platform.SendAsync(request, http.RequestAborted);
        return Results.Text($"{(int)wrote.StatusCode}:{guest}", statusCode: wrote.IsSuccessStatusCode || wrote.StatusCode == HttpStatusCode.Conflict ? 200 : (int)wrote.StatusCode);
    }

    /// <summary>The web's backchannel, a run's one fault armed in it: the merge's answer lost, or a guest's start answered late.</summary>
    private sealed class ModelFaults
    {
        public volatile bool LoseMerge;

        public volatile bool AfterCommit;

        public volatile TaskCompletionSource? HoldGuest;

        public volatile TaskCompletionSource? HeldGuest;

        /// <summary>The next merge held at the web's backchannel, before the provider has it, until released.</summary>
        public volatile TaskCompletionSource? HoldMerge;

        public volatile TaskCompletionSource? HeldMerge;
    }

    private sealed class ModelBackchannel(HttpMessageHandler inner, ModelFaults faults) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/connect/guest/merge", StringComparison.Ordinal) && faults.HoldMerge is { } held)
            {
                faults.HoldMerge = null;
                faults.HeldMerge?.TrySetResult();
                await held.Task.WaitAsync(cancellationToken);
            }
            if (path.EndsWith("/connect/guest/merge", StringComparison.Ordinal) && faults.LoseMerge)
            {
                faults.LoseMerge = false;
                if (faults.AfterCommit)
                {
                    using var _ = await base.SendAsync(request, cancellationToken);
                }
                throw new HttpRequestException("The merge's answer was lost.");
            }
            if (path.EndsWith("/connect/token", StringComparison.Ordinal) && faults.HoldGuest is { } hold && request.Content is { } content
                && (await content.ReadAsStringAsync(cancellationToken)).Contains("grant-type%3Aguest", StringComparison.Ordinal))
            {
                faults.HoldGuest = null;
                faults.HeldGuest?.TrySetResult();
                await hold.Task.WaitAsync(cancellationToken);
            }
            return await base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>One run: its schedule generated from its seed, executed hop by hop, its invariant checked.</summary>
    private sealed partial class GuestModel(int seed, WebApplication host, WebApplication web, Database db, ModelFaults faults, CancellationToken ct) : IDisposable
    {
        public void Dispose() => _browser.Dispose();

        /// <summary>Whether the run's one fault happened: its hop reached, or the merge it loses asked.</summary>
        public bool Fired { get; private set; }

        private static readonly Uri Web = new("https://web.test/");
        private static readonly Uri Provider = new("https://localhost/");

        private readonly Random _random = new(seed);
        private readonly ModelBrowser _browser = new(host, web);
        private readonly List<string> _log = [];
        private readonly Dictionary<string, string> _people = new() { ["Ada"] = $"ada{Guid.NewGuid():N}@example.test", ["Bea"] = $"bea{Guid.NewGuid():N}@example.test" };
        private readonly List<Guid> _notes = [];
        private readonly List<(string Guest, string Member, int Step, string? Person)> _moves = [];
        private readonly List<(string Person, int Step)> _signedIn = [];
        private readonly Tab[] _tabs = [new("A"), new("B")];
        private readonly List<Held> _held = [];
        private Fault _fault = null!;
        private int _hops;
        private int _step;
        private readonly List<int> _signedOut = [];

        private sealed record Fault(string Kind, int Hop, int Late);

        /// <summary>A response the browser hasn't had yet: delivered at <see cref="Due"/>, or never (lost).</summary>
        private sealed record Held(Tab Tab, Hop Hop, HttpResponseMessage Response, int Due);

        private sealed class Tab(string name)
        {
            public string Name { get; } = name;

            /// <summary>The navigation the tab follows next (a redirect, a page's refresh); null when it's at a page, or waiting.</summary>
            public Hop? Next { get; set; }

            /// <summary>Waiting on a response the browser hasn't had: nothing else happens in this tab until it has, or it's lost.</summary>
            public bool Waiting { get; set; }

            public Flow? Flow { get; set; }

            public (string Key, string Token)? Form { get; set; }

            public string? FormToken { get; set; }
        }

        /// <summary>A sign-in under way in a tab: whose, and where its provider page left it.</summary>
        private sealed class Flow(string person, string name)
        {
            public string Person { get; } = person;

            public string Name { get; } = name;

            public string? LoginReturn { get; set; }

            public string? LoginToken { get; set; }

            public bool CodeSent { get; set; }
        }

        public async Task RunAsync()
        {
            _fault = _random.Next(5) switch
            {
                0 => new Fault("lost", _random.Next(2, 24), 0),
                1 or 2 => new Fault("late", _random.Next(2, 24), _random.Next(1, 8)),
                _ => new Fault(_random.Next(2) == 0 ? "merge-lost" : "merge-lost-after-commit", -2, 0),
            };
            Log($"seed {seed}, fault {_fault}");
            var armed = _fault.Kind;
            faults.LoseMerge = _fault.Kind.StartsWith("merge-lost", StringComparison.Ordinal);
            faults.AfterCommit = _fault.Kind == "merge-lost-after-commit";
            try
            {
                // A warm browser: its antiforgery cookie had before either tab does anything else.
                await RenderAsync(_tabs[0], faultless: true);
                for (_step = 1; _step <= 48; _step++)
                {
                    await StepAsync();
                }
                await SettleAsync();
                Fired |= armed.StartsWith("merge-lost", StringComparison.Ordinal) && !faults.LoseMerge;
                await CheckAsync();
            }
            catch (Exception e) when (e is not Xunit.Sdk.XunitException)
            {
                throw new Xunit.Sdk.XunitException($"Run {seed} threw: {e}\n{string.Join("\n", _log)}");
            }
            finally
            {
                faults.LoseMerge = false;
                faults.HoldGuest?.TrySetResult();
                faults.HoldGuest = null;
                foreach (var held in _held)
                {
                    held.Response.Dispose();
                }
            }
        }

        private void Log(string line) => _log.Add($"[{_step}] {line}");

        private void Fail(string why) => throw new Xunit.Sdk.XunitException($"Run {seed}: {why}\n{string.Join("\n", _log)}");

        private Tab Other(Tab tab) => _tabs[0] == tab ? _tabs[1] : _tabs[0];

        private async Task StepAsync()
        {
            await DeliverDueAsync();
            var tab = _tabs[_random.Next(2)];
            if (tab.Waiting)
            {
                tab = Other(tab);
                if (tab.Waiting)
                {
                    await DeliverAnyAsync();
                    return;
                }
            }
            // A navigation left a moment (the person looks at another tab) while the other tab goes on.
            if (tab.Next is { } next && _random.Next(4) != 0)
            {
                // A callback on its way while the other tab's guest writes: the move and the write race for real.
                if (next.Url.AbsolutePath == "/signin-oidc" && _random.Next(3) == 0 && Other(tab) is { Waiting: false, Next: null, Form: not null } writer)
                {
                    Log($"{tab.Name} follows {Show(next.Url)} while {writer.Name} writes");
                    await Task.WhenAll(FollowAsync(tab), PostFormAsync(writer, again: false));
                    return;
                }
                await FollowAsync(tab);
                return;
            }
            if (tab.Flow is { LoginReturn: not null } flow)
            {
                await LogInAsync(tab, flow);
                return;
            }
            switch (_random.Next(11))
            {
                case 10:
                    await NavigateAsync(tab, new Uri(Web, "/anyone"), Web);
                    break;
                case 0 or 1:
                    await RenderAsync(tab);
                    await PostFormAsync(tab, again: false);
                    break;
                case 2:
                    if (tab.Form is not null)
                    {
                        await PostFormAsync(tab, again: true);
                    }
                    break;
                case 3:
                    await NavigateAsync(tab, new Uri(Web, "/anyone"), Web);
                    break;
                case 4 or 5:
                    tab.Flow = new Flow(_random.Next(2) == 0 ? "Ada" : "Bea", $"{tab.Name}{_step}");
                    Log($"{tab.Name} signs in as {tab.Flow.Person} ({tab.Flow.Name})");
                    await NavigateAsync(tab, new Uri(Web, AppSignIn.SignIn + "?returnUrl=/whoami"), Entry());
                    break;
                case 6:
                    await NavigateAsync(tab, new Uri(Web, AppSignIn.Guest + "?returnUrl=/whoami"), Entry());
                    break;
                case 7:
                    // The provider's own sign-in, from a page of its own: no web asked for it.
                    tab.Flow = new Flow(_random.Next(2) == 0 ? "Ada" : "Bea", $"{tab.Name}{_step}p");
                    Log($"{tab.Name} signs in at the provider alone as {tab.Flow.Person}");
                    await NavigateAsync(tab, new Uri(Provider, "/Identity/Account/Login?returnUrl=%2F"), Provider);
                    break;
                case 8:
                    if (_random.Next(3) == 0)
                    {
                        await SignOutAsync(tab);
                    }
                    break;
                default:
                    await DeliverAnyAsync();
                    break;
            }
        }

        private static string Show(Uri url) => url.Host + url.AbsolutePath;

        /// <summary>Where a navigation into the web comes from: its own page, or a link on another site, which carries no Strict cookie.</summary>
        private Uri Entry() => _random.Next(3) == 0 ? new Uri("https://elsewhere.test/") : Web;

        /// <summary>The form page: its antiforgery token (the browser's cookie on its way).</summary>
        private async Task RenderAsync(Tab tab, bool faultless = false)
        {
            await SendAsync(tab, new Hop(HttpMethod.Get, new Uri(Web, "/form"), Web, SameSite: true), faultless);
        }

        private async Task PostFormAsync(Tab tab, bool again)
        {
            if (!again)
            {
                if (tab.FormToken is not { } token)
                {
                    return;
                }
                tab.Form = (Guid.CreateVersion7().ToString(), token);
            }
            var (key, formToken) = tab.Form!.Value;
            _notes.Add(Guid.Parse(key));
            Log($"{tab.Name} posts form {key[^6..]}{(again ? " again" : "")}");
            if (!again && faults.HoldGuest is null && _random.Next(3) == 0)
            {
                // A slow form: its guest started, the provider's answer held, so what happens meanwhile happens between its claim and
                // its publication.
                var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                (faults.HeldGuest, faults.HoldGuest) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), hold);
                Log($"   slow: its guest's start held");
                var request = _browser.Prepare(FormHop(key, formToken));
                var posting = ArriveAsync(tab, FormHop(key, formToken), request, faultless: false);
                var started = await Task.WhenAny(faults.HeldGuest.Task, posting);
                if (started == posting)
                {
                    faults.HoldGuest = null;
                    await posting;
                    return;
                }
                tab.Waiting = true;
                var due = _step + _random.Next(1, 11);
                _pending.Add((tab, due, async () =>
                {
                    hold.TrySetResult();
                    await posting;
                }));
                return;
            }
            await SendAsync(tab, FormHop(key, formToken));
        }

        private readonly List<(Tab Tab, int Due, Func<Task> Finish)> _pending = [];

        private static Hop FormHop(string key, string token) =>
            new(HttpMethod.Post, new Uri(Web, "/note"), Web, SameSite: true, Headers: [("Idempotency-Key", key), ("RequestVerificationToken", token)]);

        private async Task NavigateAsync(Tab tab, Uri url, Uri from)
        {
            tab.Next = new Hop(HttpMethod.Get, url, from, SameSite: SameSiteOf(from, url));
            await FollowAsync(tab);
        }

        private static bool SameSiteOf(Uri from, Uri to) => from.Host == to.Host;

        private async Task FollowAsync(Tab tab)
        {
            var next = tab.Next!;
            tab.Next = null;
            await SendAsync(tab, next);
        }

        /// <summary>
        /// A hop sent from the browser as the jar holds it now; its response delivered now, held for later, or lost, as the run's
        /// fault says. Answers the response where it was delivered now.
        /// </summary>
        private async Task<HttpResponseMessage?> SendAsync(Tab tab, Hop hop, bool faultless = false)
        {
            // Sent now, with the cookies the browser holds now; some arrive later, after what other steps do meanwhile.
            var request = _browser.Prepare(hop);
            // The sign-in's own hops and the forms most of all: the races the guarantee is about are theirs.
            if (!faultless && _step < 100 && _random.Next(hop.Url.AbsolutePath is "/signin-oidc" or "/connect/authorize" or "/note" ? 3 : 8) == 0)
            {
                Log($"{tab.Name} {hop.Method} {Show(hop.Url)} on its way");
                tab.Waiting = true;
                _pending.Add((tab, _step + _random.Next(1, 9), async () => await ArriveAsync(tab, hop, request, faultless)));
                return null;
            }
            return await ArriveAsync(tab, hop, request, faultless);
        }

        private async Task<HttpResponseMessage?> ArriveAsync(Tab tab, Hop hop, HttpRequestMessage request, bool faultless)
        {
            var number = faultless ? -1 : _hops++;
            var flow = tab.Flow;
            var before = Outbox.Promotions.Keys.ToHashSet();
            var response = await _browser.SendAsync(hop.Url, request, ct);
            if (hop.Url.AbsolutePath == "/signin-oidc")
            {
                // A move is the web's callback's alone: whose sign-in it was is the flow this tab followed.
                foreach (var moved in Outbox.Promotions.Keys.Except(before))
                {
                    var arrow = moved.IndexOf("->", StringComparison.Ordinal);
                    _moves.Add((moved[..arrow], moved[(arrow + 2)..], _step, flow?.Person));
                    Log($"   moved {moved[..arrow][..6]} to {flow?.Person} ({flow?.Name})");
                }
            }
            Log($"{tab.Name} {hop.Method} {Show(hop.Url)} -> {(int)response.StatusCode}{(response.Headers.Location is { } at ? " " + at : "")}");
            if (number == _fault.Hop && _fault.Kind == "lost")
            {
                Fired = true;
                Log($"   lost");
                response.Dispose();
                return null;
            }
            if (number == _fault.Hop && _fault.Kind == "late")
            {
                Fired = true;
                Log($"   held for {_fault.Late} steps");
                tab.Waiting = true;
                _held.Add(new Held(tab, hop, response, _step + _fault.Late));
                return null;
            }
            await DeliverAsync(tab, hop, response);
            return response;
        }

        private async Task DeliverDueAsync()
        {
            foreach (var held in _held.Where(h => h.Due <= _step).ToList())
            {
                _held.Remove(held);
                Log($"{held.Tab.Name} has {Show(held.Hop.Url)}'s late answer");
                await DeliverAsync(held.Tab, held.Hop, held.Response);
            }
            foreach (var pending in _pending.Where(p => p.Due <= _step).ToList())
            {
                _pending.Remove(pending);
                Log($"{pending.Tab.Name}'s request arrives");
                await pending.Finish();
            }
        }

        private async Task DeliverAnyAsync()
        {
            if (_held.Count > 0 || _pending.Count > 0)
            {
                _step = Math.Max(_step, _held.Select(h => h.Due).Concat(_pending.Select(p => p.Due)).Min());
                await DeliverDueAsync();
            }
        }

        /// <summary>A response the browser has: its cookies kept, and where it sends the tab next.</summary>
        private async Task DeliverAsync(Tab tab, Hop hop, HttpResponseMessage response)
        {
            tab.Waiting = false;
            _browser.Keep(hop.Url, response);
            if (hop.Url.AbsolutePath == "/form" && response.StatusCode == HttpStatusCode.OK)
            {
                tab.FormToken = await response.Content.ReadAsStringAsync(ct);
            }
            if (response.Headers.Location is { } location)
            {
                var to = location.IsAbsoluteUri ? location : new Uri(hop.Url, location);
                // A redirect keeps the navigation's chain: same-site only while every address in it is the initiator's site. A 307
                // sends the same request again, its method and body kept.
                tab.Next = response.StatusCode == HttpStatusCode.TemporaryRedirect
                    ? hop with { Url = to, SameSite = hop.SameSite && SameSiteOf(hop.From, to) }
                    : new Hop(HttpMethod.Get, to, hop.From, SameSite: hop.SameSite && SameSiteOf(hop.From, to));
                if (hop.Url.AbsolutePath == "/signin-oidc" && to.Host == Web.Host && to.AbsolutePath == "/whoami")
                {
                    tab.Flow = null;
                }
                if (hop.Method == HttpMethod.Post && hop.Url.AbsolutePath == AppSignIn.SignOut)
                {
                    _signedOut.Add(_step);
                    Log("   signed out");
                }
                return;
            }
            if (hop.Url.Host == Web.Host && hop.Url.AbsolutePath == "/whoami" && response.StatusCode == HttpStatusCode.OK)
            {
                Observe(await response.Content.ReadAsStringAsync(ct));
            }
            var html = response.Content.Headers.ContentType?.MediaType == "text/html" ? await response.Content.ReadAsStringAsync(ct) : "";
            if (Refresh().Match(html) is { Success: true } refresh)
            {
                tab.Next = new Hop(HttpMethod.Get, new Uri(hop.Url, WebUtility.HtmlDecode(refresh.Groups[1].Value)), hop.Url, SameSite: true);
                return;
            }
            if (hop.Url.Host == Provider.Host && hop.Url.AbsolutePath == "/Identity/Account/Login" && tab.Flow is { } flow)
            {
                flow.LoginReturn = HttpUtility.ParseQueryString(hop.Url.Query)["ReturnUrl"] ?? "/";
                flow.LoginToken = Antiforgery().Match(html).Groups[1].Value;
                flow.CodeSent = false;
                return;
            }
            if (TryAgain().Match(html) is { Success: true } again && tab.Flow is { } refused)
            {
                // Whoever is at the browser then: the same person, or another.
                tab.Flow = _step < 100 ? new Flow(_random.Next(2) == 0 ? "Ada" : "Bea", refused.Name + "'") : refused;
                Log($"   refused ({refused.Name}): {tab.Flow.Person} tries again");
                tab.Next = new Hop(HttpMethod.Get, new Uri(hop.Url, WebUtility.HtmlDecode(again.Groups[1].Value)), hop.Url, SameSite: true);
            }
        }

        private async Task LogInAsync(Tab tab, Flow flow)
        {
            var address = _people[flow.Person];
            var page = new Uri(Provider, "/Identity/Account/Code");
            if (!flow.CodeSent)
            {
                flow.CodeSent = true;
                Log($"{tab.Name} sends {flow.Person}'s code");
                await SendAsync(tab, new Hop(HttpMethod.Post, new Uri(page + "?handler=Send"), Provider, SameSite: true,
                    Form: [("Via", "email"), ("Address", address), ("ReturnUrl", flow.LoginReturn!), ("__RequestVerificationToken", flow.LoginToken!)]));
                return;
            }
            Log($"{tab.Name} enters {flow.Person}'s code");
            flow.LoginReturn = null;
            await SendAsync(tab, new Hop(HttpMethod.Post, new Uri(page + "?handler=Verify"), Provider, SameSite: true,
                Form: [("Code", Outbox.Last(address)), ("__RequestVerificationToken", flow.LoginToken!)]));
        }

        private async Task SignOutAsync(Tab tab)
        {
            if (tab.FormToken is not { } token)
            {
                return;
            }
            Log($"{tab.Name} signs out");
            await SendAsync(tab, new Hop(HttpMethod.Post, new Uri(Web, AppSignIn.SignOut), Web, SameSite: true, Headers: [("RequestVerificationToken", token)]));
        }

        /// <summary>Every response delivered, every held one with it; then the browser signs in until someone is, each guest's work carried.</summary>
        private async Task SettleAsync()
        {
            _step = 100;
            Log("settle");
            faults.HoldGuest?.TrySetResult();
            await DeliverAnyAsync();
            while (_held.Count > 0 || _pending.Count > 0)
            {
                await DeliverAnyAsync();
            }
            _fault = new Fault("none", -2, 0);
            foreach (var tab in _tabs)
            {
                for (var hops = 0; tab.Next is not null && hops < 12; hops++)
                {
                    await FollowAsync(tab);
                }
                tab.Flow = null;
                tab.Next = null;
            }
            // Whoever a move went to first, then the other: a browser whose guest went to one recovers it as them.
            var order = _moves.Select(m => PersonOf(m.Member)).Where(p => p is not null).Select(p => p!).Concat(["Ada", "Bea", "Ada"]).Distinct().ToList();
            foreach (var person in order.Concat(order))
            {
                var tab = _tabs[0];
                if (await CallerAsync() == "Person")
                {
                    return;
                }
                tab.Flow = new Flow(person, $"settle-{person}");
                Log($"settle: signs in as {person}");
                await NavigateAsync(tab, new Uri(Web, AppSignIn.SignIn + "?returnUrl=/whoami"), Web);
                for (var hops = 0; hops < 16 && (tab.Next is not null || tab.Flow?.LoginReturn is not null); hops++)
                {
                    if (tab.Next is not null)
                    {
                        await FollowAsync(tab);
                    }
                    else
                    {
                        await LogInAsync(tab, tab.Flow!);
                    }
                }
            }
            if (await CallerAsync() != "Person")
            {
                Fail("the browser couldn't sign anyone in once every response had arrived");
            }
        }

        /// <summary>Who the browser is now, as a page of the web reads it: the kind of caller.</summary>
        private async Task<string> CallerAsync()
        {
            using var response = await _browser.SendAsync(new Hop(HttpMethod.Get, new Uri(Web, "/whoami"), Web, SameSite: true), ct);
            _browser.Keep(new Uri(Web, "/whoami"), response);
            var caller = response.StatusCode == HttpStatusCode.OK ? Observe(await response.Content.ReadAsStringAsync(ct)) : $"{(int)response.StatusCode}";
            Log($"settle: the browser is {caller}");
            return caller;
        }

        /// <summary>A page's answer of who the browser is, kept where it's a person: who the web signed in, as it is.</summary>
        private string Observe(string whoami)
        {
            var at = whoami.IndexOf(':', StringComparison.Ordinal);
            var (kind, subject) = (whoami[..at], whoami[(at + 1)..]);
            if (kind == "Person")
            {
                var person = PersonOf(subject) ?? subject;
                _signedIn.Add((person, _step));
                Log($"   the browser is {person}");
            }
            return kind;
        }

        private string? PersonOf(string member) => _people.Keys.FirstOrDefault(p => SubjectOf(p) == member);

        private string? SubjectOf(string person)
        {
            using var scope = host.Services.CreateScope();
            return scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<Microsoft.AspNetCore.Identity.IdentityUser>>()
                .FindByEmailAsync(_people[person]).GetAwaiter().GetResult()?.Id;
        }

        /// <summary>
        /// The guarantee, from what committed: every guest's work this browser wrote moved at most once, to the person whose sign-in's
        /// callback moved it, with every note it wrote; or it's still the guest's, which only a sign-out ended; and no other person
        /// was signed in over a moved guest before its member recovered it.
        /// </summary>
        private async Task CheckAsync()
        {
            var written = new Dictionary<Guid, string>();
            await using (var owner = new Npgsql.NpgsqlConnection(db.Owner))
            {
                await owner.OpenAsync(ct);
                await using var read = new Npgsql.NpgsqlCommand("select id, tenant from notes where id = any($1)", owner) { Parameters = { new() { Value = _notes.ToArray() } } };
                await using var reader = await read.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    written[reader.GetGuid(0)] = reader.GetString(1);
                }
            }
            foreach (var (guest, notes) in written.GroupBy(n => n.Value, n => n.Key).Select(g => (g.Key, g.ToHashSet())))
            {
                var done = (long)(await OwnerScalarAsync(db, $"select count(*) from identity.levee_guest_moves where guest = '{guest}' and state = 'done'"))!;
                var committed = (long)(await OwnerScalarAsync(db, $"select count(*) from levee_audit where operation = 'identity.move_guest_notes' and scope = '{guest}'"))!;
                if (done > 1 || committed > 1 || done != committed)
                {
                    Fail($"guest {guest} moved {done} times by Identity's record and {committed} by the app's");
                }
                if (done == 0)
                {
                    // Discarded only by the browser's own sign-out, which ended the guest's session.
                    if (_signedOut.Count == 0 || (long)(await OwnerScalarAsync(db, $"select count(*) from identity.levee_ended_sessions where subject = '{guest}'"))! == 0)
                    {
                        Fail($"guest {guest}'s {notes.Count} notes are stranded: never moved, and no sign-out ended it");
                    }
                    continue;
                }
                var member = (string)(await OwnerScalarAsync(db, $"select member from identity.levee_guest_moves where guest = '{guest}' and state = 'done'"))!;
                if (_moves.Where(m => m.Guest == guest).ToList() is not [var move] || move.Member != member)
                {
                    Fail($"guest {guest}'s move to {member} isn't one callback's");
                }
                else if (move.Person is null || SubjectOf(move.Person) != member)
                {
                    Fail($"guest {guest} moved to {PersonOf(member)}, in the callback of {move.Person}'s sign-in");
                }
                if (!notes.IsSubsetOf(Outbox.MovedNotes.GetValueOrDefault(guest) ?? []))
                {
                    Fail($"guest {guest} wrote a note its move never read: {string.Join(", ", notes.Except(Outbox.MovedNotes.GetValueOrDefault(guest) ?? []))}");
                }
            }
            // A browser whose guest moved to one person signs no one else in before them, unless it signed out first.
            foreach (var move in _moves)
            {
                var person = PersonOf(move.Member);
                var other = _signedIn.FirstOrDefault(s => s.Step >= move.Step && s.Person != person);
                if (other.Person is not null && !_signedIn.Any(s => s.Person == person && s.Step >= move.Step && s.Step <= other.Step)
                    && !_signedOut.Any(o => o >= move.Step && o <= other.Step))
                {
                    Fail($"{other.Person} was signed in over guest {move.Guest}'s work, which moved to {person}, before {person} had it");
                }
            }
        }
    }

    /// <summary>One request of a browser: from the page (or address) it was made from, same-site or not along its chain.</summary>
    private sealed record Hop(HttpMethod Method, Uri Url, Uri From, bool SameSite, (string Key, string Value)[]? Form = null, (string Key, string Value)[]? Headers = null);

    /// <summary>
    /// A browser across the two sites, one request at a time: its cookies kept per site and path as their responses arrive, each
    /// sent as its SameSite says (Strict along a same-site chain alone, Lax on a top-level GET too, None always).
    /// </summary>
    private sealed class ModelBrowser(WebApplication host, WebApplication web) : IDisposable
    {
        public void Dispose()
        {
            _host.Dispose();
            _web.Dispose();
        }

        private readonly HttpMessageInvoker _host = new(host.GetTestServer().CreateHandler());
        private readonly HttpMessageInvoker _web = new(web.GetTestServer().CreateHandler());
        private readonly Dictionary<(string Host, string Name, string Path), (string Value, string SameSite)> _jar = [];

        public async Task<HttpResponseMessage> SendAsync(Hop hop, CancellationToken ct) => await SendAsync(hop.Url, Prepare(hop), ct);

        public async Task<HttpResponseMessage> SendAsync(Uri url, HttpRequestMessage request, CancellationToken ct)
        {
            var response = await (url.Host == "web.test" ? _web : _host).SendAsync(request, ct);
            await response.Content.LoadIntoBufferAsync(ct);
            return response;
        }

        /// <summary>The request a hop is, the cookies the browser holds now on it.</summary>
        public HttpRequestMessage Prepare(Hop hop)
        {
            var request = new HttpRequestMessage(hop.Method, hop.Url);
            if (hop.Form is { } form)
            {
                request.Content = new FormUrlEncodedContent(form.Select(f => KeyValuePair.Create(f.Key, f.Value)));
                request.Headers.Add("Origin", hop.From.GetLeftPart(UriPartial.Authority));
            }
            foreach (var (key, value) in hop.Headers ?? [])
            {
                request.Headers.Add(key, value);
            }
            var sent = _jar.Where(c => c.Key.Host == hop.Url.Host && hop.Url.AbsolutePath.StartsWith(c.Key.Path, StringComparison.OrdinalIgnoreCase)
                && (c.Value.SameSite switch
                {
                    "strict" => hop.SameSite,
                    "lax" => hop.SameSite || hop.Method == HttpMethod.Get,
                    _ => true,
                })).Select(c => $"{c.Key.Name}={c.Value.Value}").ToList();
            if (sent.Count > 0)
            {
                request.Headers.Add("Cookie", string.Join("; ", sent));
            }
            return request;
        }

        /// <summary>The cookies a response sets, kept as the browser receives it.</summary>
        public void Keep(Uri url, HttpResponseMessage response)
        {
            foreach (var set in response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [])
            {
                var parts = set.Split(';', StringSplitOptions.TrimEntries);
                var at = parts[0].IndexOf('=', StringComparison.Ordinal);
                var (name, value) = (parts[0][..at], parts[0][(at + 1)..]);
                var path = parts.FirstOrDefault(p => p.StartsWith("path=", StringComparison.OrdinalIgnoreCase))?[5..] ?? "/";
                var sameSite = parts.FirstOrDefault(p => p.StartsWith("samesite=", StringComparison.OrdinalIgnoreCase))?[9..].ToLowerInvariant() ?? "lax";
                var gone = value.Length == 0 || parts.Any(p => p.StartsWith("expires=", StringComparison.OrdinalIgnoreCase)
                    && DateTimeOffset.TryParse(p[8..], System.Globalization.CultureInfo.InvariantCulture, out var expires) && expires < DateTimeOffset.UtcNow)
                    || parts.Any(p => p.Equals("max-age=0", StringComparison.OrdinalIgnoreCase));
                if (gone)
                {
                    _jar.Remove((url.Host, name, path));
                }
                else
                {
                    _jar[(url.Host, name, path)] = (value, sameSite);
                }
            }
        }
    }
}
