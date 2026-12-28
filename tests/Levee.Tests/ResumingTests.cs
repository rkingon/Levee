using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Levee.AspNetCore;
using Levee.Client;
using Levee.Generated;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Levee.Tests;

/// <summary>
/// A resumable subscription's stream hands its reader a position after what it read, sealed and bound to the stream; a
/// reader that opens it again with one, on any replica sharing the key ring, is sent what changed since, and one whose
/// position doesn't hold is told to discard what it holds and reads what is.
/// </summary>
public sealed partial class ResumingTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly ChangeLog _log = new();
    private readonly Channel<ChangeSignal> _signals = Channel.CreateUnbounded<ChangeSignal>();
    private readonly IDataProtectionProvider _ring = new EphemeralDataProtectionProvider();
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private readonly List<WebApplication> _hosts = [];
    private readonly List<DirectoryInfo> _rings = [];
    private Principal _caller = new Member("ada", "acme");

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            await host.DisposeAsync();
        }
        foreach (var ring in _rings)
        {
            ring.Delete(recursive: true);
        }
    }

    private readonly Store _store = new();

    private async Task<HttpClient> HostAsync(bool keyRing = true, IAccessPolicy? access = null, TimeSpan? recheck = null,
        DirectoryInfo? keys = null, Logs? logs = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(_store)
            .AddSingleton(access ?? new TestAccess())
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddSingleton(_log)
            .AddSingleton(_signals)
            .AddSingleton<TimeProvider>(_time)
            .AddScoped<IChangeSignals, LogSignals>()
            .AddLeveeOperations(builder.Configuration, o =>
            {
                o.SubscriptionRecheck = recheck ?? TimeSpan.FromMinutes(5);
                o.Membership(m => m.Role("editor", "member").Role("viewer", "member").Assignable("member", "notes.export"));
            });
        if (keys is not null)
        {
            if (!_rings.Contains(keys))
            {
                _rings.Add(keys);
            }
            builder.Services.AddDataProtection().SetApplicationName("probe").PersistKeysToFileSystem(keys);
        }
        else if (keyRing)
        {
            builder.Services.AddSingleton(_ring);
        }
        var app = builder.Build();
        _hosts.Add(app);
        app.MapLeveeOperations(_ => _caller);
        await app.StartAsync(Ct);
        return app.GetTestClient();
    }

    private static Uri Events(string tenant = "acme", string? filter = null) =>
        new($"/ops/probe.log/events?input={Uri.EscapeDataString(filter is null ? $$"""{"tenant":"{{tenant}}"}""" : $$"""{"tenant":"{{tenant}}","filter":"{{filter}}"}""")}", UriKind.Relative);

    /// <summary>What the stream says until <paramref name="until"/> is said, its lines; <paramref name="after"/> sent as <c>Last-Event-ID</c>.</summary>
    private static async Task<(List<string> Said, HttpResponseMessage Response)> ReadAsync(HttpClient http, Func<List<string>, bool> until, string? after = null,
        string tenant = "acme", string? filter = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var request = new HttpRequestMessage(HttpMethod.Get, Events(tenant, filter));
        if (after is not null)
        {
            request.Headers.TryAddWithoutValidation("Last-Event-ID", after);
        }
        var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        var said = new List<string>();
        while (!until(said) && await reader.ReadLineAsync(timeout.Token) is { } line)
        {
            if (line.Length > 0)
            {
                said.Add(line);
            }
        }
        return (said, response);
    }

    /// <summary>The code of the problem a stream's last data line holds.</summary>
    private static string? Code(string data) => System.Text.Json.JsonDocument.Parse(data["data: ".Length..]).RootElement.GetProperty("code").GetString();

    private static string? LastId(List<string> said) => said.LastOrDefault(l => l.StartsWith("id: ", StringComparison.Ordinal))?[4..];

    private static string[] Items(List<string> said) =>
        [.. said.Where(l => l.StartsWith("data: {", StringComparison.Ordinal)).Select(l => Regex.Match(l, "\"text\":\"([^\"]*)\"").Groups[1].Value)];

    private static Func<List<string>, bool> Positions(int count) => said => said.Count(l => l == "event: position") >= count && said.Last().StartsWith("id", StringComparison.Ordinal);

    [Fact]
    public async Task A_fresh_open_sends_what_is_then_its_position_then_follows()
    {
        _log.Append("one", "two");
        var http = await HostAsync();

        var (said, response) = await ReadAsync(http, Positions(1));

        Assert.True(response.Headers.Contains("Levee-Resumes"));
        Assert.Equal(["one", "two"], Items(said));
        Assert.NotNull(LastId(said));
        Assert.DoesNotContain("event: reset", said);
        Assert.DoesNotContain("event: resumed", said);
    }

    [Fact]
    public async Task Resumed_on_another_replica_it_sends_only_what_changed_since_though_no_signal_said_so()
    {
        _log.Append("one");
        var first = await HostAsync();
        var second = await HostAsync();
        var (opened, _) = await ReadAsync(first, Positions(1));
        // Written while no stream was open: no signal reaches anyone.
        _log.Append("two", "three");

        var (resumed, _) = await ReadAsync(second, Positions(1), after: LastId(opened));

        Assert.Equal("event: resumed", resumed.First(l => l.StartsWith("event: ", StringComparison.Ordinal) && l != "event: keepalive"));
        Assert.Equal(["two", "three"], Items(resumed));
        Assert.NotEqual(LastId(opened), LastId(resumed));
    }

    [Fact]
    public async Task A_position_that_doesnt_hold_is_a_reset_then_what_is()
    {
        _log.Append("one");
        var http = await HostAsync();
        var (opened, _) = await ReadAsync(http, Positions(1));
        var token = LastId(opened)!;

        var tampered = await ReadAsync(http, Positions(1), after: token[..^2] + (token[^2] == 'A' ? "BB" : "AA"));
        _caller = new Member("bob", "acme");
        var other = await ReadAsync(http, Positions(1), after: token);
        _caller = new Member("ada", "acme2");
        var elsewhere = await ReadAsync(http, Positions(1), after: token, tenant: "acme2");
        _caller = new Member("ada", "acme");
        // The same caller, subscription and scope, another input.
        var filtered = await ReadAsync(http, Positions(1), after: token, filter: "other");
        _time.Advance(TimeSpan.FromHours(2));
        var expired = await ReadAsync(http, Positions(1), after: token);

        foreach (var (said, _) in new[] { tampered, other, elsewhere, filtered, expired })
        {
            Assert.Equal("event: reset", said.First(l => l.StartsWith("event: ", StringComparison.Ordinal) && l != "event: keepalive"));
            Assert.Equal(["one"], Items(said));
        }
    }

    [Fact]
    public async Task A_position_sealed_by_a_replica_with_a_ring_of_its_own_is_a_reset_the_Host_warns_of_once_and_an_altered_one_isnt()
    {
        _log.Append("one");
        var logs = new Logs();
        // Each replica's ring persisted apart, as a ring each made for itself is: its keys its own.
        var first = await HostAsync(keys: Directory.CreateTempSubdirectory("levee-ring-"));
        var apart = await HostAsync(keys: Directory.CreateTempSubdirectory("levee-ring-"), logs: logs);
        var token = LastId((await ReadAsync(apart, Positions(1))).Said)!;
        var sealedElsewhere = LastId((await ReadAsync(first, Positions(1))).Said)!;

        var altered = await ReadAsync(apart, Positions(1), after: token[..^2] + (token[^2] == 'A' ? "BB" : "AA"));
        static bool Told((LogLevel Level, string Message, Exception? _) e) => e.Level == LogLevel.Warning && e.Message.Contains("key ring doesn't hold", StringComparison.Ordinal);
        Assert.DoesNotContain(logs.Entries, Told);
        var elsewhere = await ReadAsync(apart, Positions(1), after: sealedElsewhere);
        await ReadAsync(apart, Positions(1), after: sealedElsewhere);

        foreach (var (said, _) in new[] { altered, elsewhere })
        {
            Assert.Equal("event: reset", said.First(l => l.StartsWith("event: ", StringComparison.Ordinal) && l != "event: keepalive"));
        }
        var warned = Assert.Single(logs.Entries, Told);
        Assert.Contains("probe.log", warned.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: one key ring every replica shares", warned.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_position_expired_under_a_key_its_ring_rotated_from_and_still_holds_is_a_reset_the_Host_doesnt_warn_of()
    {
        _log.Append("one");
        var logs = new Logs();
        var ring = Directory.CreateTempSubdirectory("levee-ring-");
        var sealer = await HostAsync(keys: ring);
        var token = LastId((await ReadAsync(sealer, Positions(1))).Said)!;
        // The ring rotates: a new key seals from now on, the one the position was sealed under still held, as a Host started
        // since reads it.
        _hosts[^1].Services.GetRequiredService<IKeyManager>().CreateNewKey(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(90));
        var rotated = await HostAsync(keys: ring, logs: logs);
        Assert.NotEqual(KeyOf(token), KeyOf(LastId((await ReadAsync(rotated, Positions(1))).Said)!));
        _time.Advance(TimeSpan.FromHours(2));

        var expired = await ReadAsync(rotated, Positions(1), after: token);

        Assert.Equal("event: reset", expired.Said.First(l => l.StartsWith("event: ", StringComparison.Ordinal) && l != "event: keepalive"));
        Assert.DoesNotContain(logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("key ring doesn't hold", StringComparison.Ordinal));
    }

    private static Guid KeyOf(string token) => new(Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlDecode(token).AsSpan(4, 16));

    [Fact]
    public async Task A_position_a_staff_connected_client_was_handed_is_a_reset_for_another_client_of_the_same_staff()
    {
        _log.Append("one");
        _caller = Connected("https://one.example/client.json");
        var http = await HostAsync(access: new Everyone());
        var (opened, _) = await ReadAsync(http, Positions(1));

        var same = await ReadAsync(http, Positions(1), after: LastId(opened));
        _caller = Connected("https://two.example/client.json");
        var other = await ReadAsync(http, Positions(1), after: LastId(opened));

        Assert.Equal("event: resumed", same.Said.First(l => l.StartsWith("event: ", StringComparison.Ordinal) && l != "event: keepalive"));
        Assert.Equal("event: reset", other.Said.First(l => l.StartsWith("event: ", StringComparison.Ordinal) && l != "event: keepalive"));
    }

    [Fact]
    public async Task A_staff_connections_stream_opens_only_with_the_credential_its_record_was_made_of_to_ask_again()
    {
        _log.Append("one");
        _caller = new StaffConnected("kim", "https://one.example/client.json", Words);
        var http = await HostAsync(access: new Everyone());

        var (said, response) = await ReadAsync(http, _ => false);

        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(Items(said));
    }

    private static readonly IReadOnlySet<string> Words = new HashSet<string>(["member"], StringComparer.Ordinal);

    /// <summary>A staff connection's record as the mapping makes it: bound to its connection and to the credential its stream asks again.</summary>
    private static StaffConnected Connected(string client, Holding? holding = null)
    {
        var connected = new StaffConnected("kim", client, Words);
        StaffDelegation.Keep(connected, new StaffConsent("consent", Guid.NewGuid(), "https://app.test/ops", client), holding ?? new Holding());
        return connected;
    }

    private sealed class Holding : IRecheckedCredential
    {
        public volatile CredentialHold Now = CredentialHold.Holds;

        public Task<CredentialHold> HoldsAsync(CancellationToken ct) => Task.FromResult(Now);
    }

    [Fact]
    public async Task A_stream_whose_token_expired_says_open_it_again_and_goes_on_from_its_position_with_a_fresh_one()
    {
        var holding = new Holding();
        _caller = Connected("https://one.example/client.json", holding);
        _log.Append("one");
        var http = await HostAsync(access: new Everyone(), recheck: TimeSpan.FromMilliseconds(50));
        var (opened, _) = await ReadAsync(http, said =>
        {
            if (Positions(1)(said))
            {
                holding.Now = CredentialHold.Expired;
            }
            return false;
        });
        _log.Append("two", "three");
        _caller = Connected("https://one.example/client.json");
        var (again, _) = await ReadAsync(http, Positions(1), after: LastId(opened));

        Assert.Equal("event: error", opened[^2]);
        var problem = System.Text.Json.JsonDocument.Parse(opened[^1]["data: ".Length..]).RootElement;
        Assert.Equal((LeveeErrors.CredentialExpired, true), (problem.GetProperty("code").GetString(), problem.GetProperty("transient").GetBoolean()));
        Assert.Contains("event: resumed", again);
        Assert.Equal(["one", "two", "three"], [.. Items(opened[..^1]), .. Items(again)]);
    }

    [Theory]
    [InlineData(false, "unauthenticated")]
    [InlineData(true, "access.suspended")]
    public async Task A_stream_whose_credential_is_gone_or_whose_caller_lost_access_as_its_token_expired_ends_for_good(bool expired, string code)
    {
        var (holding, access) = (new Holding(), new Revocable());
        _caller = Connected("https://one.example/client.json", holding);
        _log.Append("one");
        var http = await HostAsync(access: access, recheck: TimeSpan.FromMilliseconds(50));
        var (said, _) = await ReadAsync(http, said =>
        {
            if (Positions(1)(said))
            {
                access.Revoked = expired;
                holding.Now = expired ? CredentialHold.Expired : CredentialHold.Gone;
            }
            return false;
        });

        Assert.Equal("event: error", said[^2]);
        Assert.Equal(code, Code(said[^1]));
    }

    private sealed record StaffConnected(string Subject, string Client, IReadOnlySet<string> Access) : Principal(Subject), IStaffDelegatePrincipal
    {
        public override SubjectKind Kind => SubjectKind.Operator;
    }

    private sealed class Everyone : IAccessPolicy
    {
        public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult<Error?>(null);
    }

    [Fact]
    public async Task A_position_its_source_no_longer_keeps_is_a_reset_up_front_or_as_the_replay_finds_the_gap()
    {
        _log.Append("one");
        var http = await HostAsync();
        var (opened, _) = await ReadAsync(http, Positions(1));
        _log.Append("two", "three");
        _log.Floor = 2;
        var gone = await ReadAsync(http, Positions(1), after: LastId(opened));
        _log.Floor = 0;
        _log.GapAfter = 2;
        var gap = await ReadAsync(http, Positions(1), after: LastId(opened));

        Assert.Equal("event: reset", gone.Said.First(l => l.StartsWith("event: ", StringComparison.Ordinal) && l != "event: keepalive"));
        Assert.Equal(["one", "two", "three"], Items(gone.Said));
        // Resumed, then the replay found its gap: told to discard what it holds, then what is.
        var events = gap.Said.Where(l => l.StartsWith("event: ", StringComparison.Ordinal) && l != "event: keepalive").ToList();
        Assert.Equal(["event: resumed", "event: following", "event: reset"], events.Take(3));
        Assert.Equal(["two", "one", "two", "three"], Items(gap.Said));
    }

    [Fact]
    public async Task A_stream_broken_off_before_its_first_position_holds_none_and_one_broken_mid_run_resumes_from_the_last()
    {
        _log.Append("one", "two");
        var http = await HostAsync();
        var (opening, _) = await ReadAsync(http, said => Items(said).Length == 1);
        var (opened, _) = await ReadAsync(http, Positions(1));
        _log.Append("three", "four");
        await _signals.Writer.WriteAsync(new ChangeSignal("probe.logged", null, "acme"), Ct);
        // Broken off once the run's first item is read, before its position.
        var (midRun, _) = await ReadAsync(http, said => Items(said).Contains("three"), after: LastId(opened));
        // The reader holds the last position it was handed: the one before the run it broke off in.
        var (again, _) = await ReadAsync(http, Positions(1), after: LastId(midRun) ?? LastId(opened));

        Assert.Null(LastId(opening));
        Assert.Null(LastId(midRun));
        Assert.Equal(["three", "four"], Items(again));
    }

    [Fact]
    public async Task A_subscription_that_reads_whole_ignores_a_position_and_says_nothing_of_resuming()
    {
        var http = await HostAsync();

        var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/ops/probe.ticks/events?input={\"count\":2}", UriKind.Relative));
        request.Headers.TryAddWithoutValidation("Last-Event-ID", "anything");
        using var response = await http.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        Assert.False(response.Headers.Contains("Levee-Resumes"));
        Assert.DoesNotContain("reset", body, StringComparison.Ordinal);
        Assert.DoesNotContain("id:", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_host_with_no_key_ring_to_seal_positions_reads_its_streams_whole()
    {
        _log.Append("one");
        var http = await HostAsync(keyRing: false);

        var (said, response) = await ReadAsync(http, said => said.Contains("event: following"), after: "anything");

        Assert.False(response.Headers.Contains("Levee-Resumes"));
        Assert.Equal(["one"], Items(said));
        Assert.DoesNotContain(said, l => l.StartsWith("id:", StringComparison.Ordinal) || l == "event: reset");
    }

    private static LeveeClient Client(HttpClient http) => new(http, LeveeComposition.Catalog, new LeveeClientOptions { Retries = 0 });

    /// <summary>What a resumed stream reads, in order, up to and including its first position.</summary>
    private static async Task<List<string>> ResumedAsync<TItem>(Task<Result<LeveeSubscription<ResumableEvent<TItem>>>> opening, Func<TItem, string> item, bool toEnd = false)
    {
        var opened = await opening;
        await using var stream = opened.Value;
        var read = new List<string>();
        await foreach (var each in stream.WithCancellation(Ct))
        {
            read.Add(each.Kind switch
            {
                ResumableEventKind.Item => item(each.Item),
                ResumableEventKind.Position => "@" + (each.Position is null ? "none" : "held"),
                _ => each.Kind.ToString(),
            });
            if (each.Kind == ResumableEventKind.Position && !toEnd)
            {
                break;
            }
        }
        return read;
    }

    [Fact]
    public async Task A_client_reads_a_reset_first_on_every_fresh_open_and_resumed_first_past_a_position_it_holds()
    {
        _log.Append("one");
        var client = Client(await HostAsync());
        string? position = null;
        var opening = await client.ResumeAsync(new FollowLog("acme"), null, Ct);
        await using (var stream = opening.Value)
        {
            await foreach (var each in stream.WithCancellation(Ct))
            {
                if (each.Kind == ResumableEventKind.Position)
                {
                    position = each.Position;
                    break;
                }
            }
        }
        _log.Append("two");

        var fresh = await ResumedAsync(client.ResumeAsync(new FollowLog("acme"), null, Ct), e => e.Text);
        var resumed = await ResumedAsync(client.ResumeAsync(new FollowLog("acme"), position, Ct), e => e.Text);
        var whole = await ResumedAsync(client.ResumeAsync(new Ticks(2), "anything", Ct), t => t.Number.ToString(System.Globalization.CultureInfo.InvariantCulture), toEnd: true);

        Assert.Equal(["Reset", "one", "two", "@held"], fresh);
        Assert.Equal(["Resumed", "two", "@held"], resumed);
        // A handler that doesn't resume reads whole: told so first, as a fresh open is.
        Assert.Equal(["Reset", "1", "2"], whole);
    }

    [Fact]
    public async Task In_process_a_resumable_subscriptions_items_are_its_items_alone()
    {
        _log.Append("one", "two");
        await HostAsync();
        var dispatcher = _hosts[0].Services.GetRequiredService<Dispatcher>();
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var opened = await dispatcher.SubscribeAsync(new FollowLog("acme"), new Member("ada", "acme"), reading.Token);
        var read = new List<string>();
        await foreach (var entry in opened.Value.WithCancellation(reading.Token))
        {
            read.Add(entry.Text);
            if (read.Count == 2)
            {
                // Past the position it yielded after what is: the next item is the change, no mark between.
                _log.Append("three");
                await _signals.Writer.WriteAsync(new ChangeSignal("probe.logged", null, "acme"), Ct);
            }
            if (read.Count == 3)
            {
                await reading.CancelAsync();
                break;
            }
        }

        Assert.Equal(["one", "two", "three"], read);
    }

    [Fact]
    public async Task A_recheck_that_refuses_mid_replay_ends_it_with_nothing_after_its_error()
    {
        var access = new Revocable();
        _log.Append("one");
        var http = await HostAsync(access: access, recheck: TimeSpan.FromMilliseconds(50));
        var (opened, _) = await ReadAsync(http, Positions(1));
        _log.Append([.. Enumerable.Range(0, 50).Select(i => $"n{i}")]);
        _log.Slow = TimeSpan.FromMilliseconds(20);

        // Read to its end: the refusal is the last thing it says.
        var (replayed, _) = await ReadAsync(http, said =>
        {
            if (Items(said).Length == 2)
            {
                access.Revoked = true;
            }
            return false;
        }, after: LastId(opened));

        Assert.Equal("event: error", replayed[^2]);
        Assert.Equal("access.suspended", Code(replayed[^1]));
        Assert.True(Items(replayed).Length < 51);
    }

    [Fact]
    public async Task A_member_whose_role_changes_under_a_replay_ends_it_and_its_position_no_longer_holds()
    {
        _store.Roles = ["editor"];
        _caller = new Editor("ada", "acme");
        _log.Append("one");
        var http = await HostAsync(access: new Revocable(), recheck: TimeSpan.FromMilliseconds(50));
        var (opened, _) = await ReadAsync(http, Positions(1));
        _log.Append([.. Enumerable.Range(0, 50).Select(i => $"n{i}")]);
        _log.Slow = TimeSpan.FromMilliseconds(20);

        // Both roles may read it: only what it was read as tells them apart.
        var (replayed, _) = await ReadAsync(http, said =>
        {
            if (Items(said).Length == 2)
            {
                _store.Roles = ["viewer"];
            }
            return false;
        }, after: LastId(opened));
        _log.Slow = TimeSpan.Zero;
        var (again, _) = await ReadAsync(http, Positions(1), after: LastId(opened));

        Assert.Equal("event: error", replayed[^2]);
        Assert.Equal(LeveeErrors.ViewChanged, Code(replayed[^1]));
        Assert.Equal("event: reset", again.First(l => l.StartsWith("event: ", StringComparison.Ordinal) && l != "event: keepalive"));
    }

    [Fact]
    public async Task A_member_whose_roles_are_read_again_in_another_order_replays_on()
    {
        _store.Roles = ["editor", "viewer"];
        _caller = new Editor("ada", "acme");
        _log.Append("one");
        var http = await HostAsync(access: new Revocable(), recheck: TimeSpan.FromMilliseconds(50));
        var (opened, _) = await ReadAsync(http, Positions(1));
        _log.Append([.. Enumerable.Range(0, 50).Select(i => $"n{i}")]);
        _log.Slow = TimeSpan.FromMilliseconds(20);

        // The same set, as a store may read it: what it was read as is the set, never its order.
        var (replayed, _) = await ReadAsync(http, said =>
        {
            if (Items(said).Length == 2)
            {
                _store.Roles = ["viewer", "editor", "viewer"];
            }
            return Items(said).Length >= 50 || said.Contains("event: error");
        }, after: LastId(opened));
        _log.Slow = TimeSpan.Zero;

        Assert.DoesNotContain("event: error", replayed);
        Assert.Equal(50, Items(replayed).Length);
    }

    [Fact]
    public async Task A_member_whose_tenant_role_grants_otherwise_under_the_same_id_ends_a_replay_and_one_granting_the_same_replays_on()
    {
        var role = Guid.CreateVersion7();
        _store.Pinned = new PinnedRoles(["viewer"], [role], null, [], ["member", "notes.export"]);
        _caller = new Editor("ada", "acme");
        _log.Append("one");
        var http = await HostAsync(access: new Revocable(), recheck: TimeSpan.FromMilliseconds(50));
        var (opened, _) = await ReadAsync(http, Positions(1));
        _log.Append([.. Enumerable.Range(0, 50).Select(i => $"n{i}")]);
        _log.Slow = TimeSpan.FromMilliseconds(20);

        // Read again granting the same words: the same view.
        var (same, _) = await ReadAsync(http, said =>
        {
            if (Items(said).Length == 2)
            {
                _store.Pinned = new PinnedRoles(["viewer"], [role], null, [], ["notes.export", "member"]);
            }
            return Items(said).Length >= 50 || said.Contains("event: error");
        }, after: LastId(opened));
        // The role edited under its id: what it was read as no longer holds, though the viewer's word still admits it.
        var (edited, _) = await ReadAsync(http, said =>
        {
            if (Items(said).Length == 2)
            {
                _store.Pinned = new PinnedRoles(["viewer"], [role], null, [], ["member"]);
            }
            return false;
        }, after: LastId(opened));
        _log.Slow = TimeSpan.Zero;

        Assert.DoesNotContain("event: error", same);
        Assert.Equal("event: error", edited[^2]);
        Assert.Equal(LeveeErrors.ViewChanged, Code(edited[^1]));
    }

    private sealed record Editor(string Subject, string ScopeKey) : Principal(Subject), IMemberPrincipal, IScopedPrincipal;

    [Refuses("access.suspended")]
    private sealed class Revocable : IAccessPolicy
    {
        public volatile bool Revoked;

        public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
            ValueTask.FromResult(Revoked ? Error.Forbidden("access.suspended", "Not any more.") : null);
    }

    /// <summary>Signals a test writes, watched as Levee's own are.</summary>
    private sealed class LogSignals(Channel<ChangeSignal> signals, CurrentSubscription current) : IChangeSignals
    {
        public Task RaiseAsync(string kind, string? key, CancellationToken ct) => throw new NotSupportedException();

        public Task RaiseAsync(string kind, string? key, string scope, CancellationToken ct) => throw new NotSupportedException();

        public Task<IAsyncEnumerable<ChangeSignal>> WatchAsync(string kind, CancellationToken ct) =>
            Task.FromResult(current.Followed(signals.Reader.ReadAllAsync(ct)));
    }
}

/// <summary>A durable, ordered log of changes, each at its sequence number: what a feed is to a resumable handler.</summary>
internal sealed class ChangeLog
{
    private readonly List<LogEntry> _entries = [];

    /// <summary>The oldest sequence number still kept.</summary>
    public int Floor { get; set; }

    /// <summary>Past this sequence number a replay finds what it reads pruned; 0 for none.</summary>
    public int GapAfter { get; set; }

    /// <summary>How long each entry takes to read.</summary>
    public TimeSpan Slow { get; set; }

    public void Append(params string[] texts)
    {
        lock (_entries)
        {
            foreach (var text in texts)
            {
                _entries.Add(new LogEntry(_entries.Count + 1, text));
            }
        }
    }

    public (IReadOnlyList<LogEntry> Entries, int Head) Since(int after)
    {
        lock (_entries)
        {
            return ([.. _entries.Where(e => e.Sequence > after)], _entries.Count);
        }
    }
}

public sealed record LogEntry(int Sequence, string Text);

[Operation("probe.log", "member")]
public sealed record FollowLog(string Tenant, string? Filter = null) : ISubscription<LogEntry>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Watches, then reads the log in what it says at once with its head, then each change past the last position.</summary>
// Resolved as it runs: the other tests' hosts register no log and no signals, and every handler is checked as they're built.
internal sealed class FollowLogHandler(IServiceProvider services) : IResumableSubscriptionHandler<FollowLog, LogEntry>
{
    private ChangeLog log => services.GetRequiredService<ChangeLog>();

    private IChangeSignals signals => services.GetRequiredService<IChangeSignals>();

    public async IAsyncEnumerable<Resumable<LogEntry>> SubscribeAsync(FollowLog subscription, SubscriptionContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        var changes = await signals.WatchAsync("probe.logged", ct);
        var (entries, head) = log.Since(0);
        foreach (var entry in entries)
        {
            yield return entry;
        }
        yield return Resumable.At(head.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await foreach (var each in Follow(changes, head, gaps: false, ct))
        {
            yield return each;
        }
    }

    public async Task<IAsyncEnumerable<Resumable<LogEntry>>?> ResumeAsync(FollowLog subscription, string after, SubscriptionContext context, CancellationToken ct)
    {
        var changes = await signals.WatchAsync("probe.logged", ct);
        var at = int.Parse(after, System.Globalization.CultureInfo.InvariantCulture);
        return at < log.Floor ? null : Follow(changes, at, gaps: true, ct, now: true);
    }

    private async IAsyncEnumerable<Resumable<LogEntry>> Follow(IAsyncEnumerable<ChangeSignal> changes, int at, bool gaps,
        [EnumeratorCancellation] CancellationToken ct, bool now = false)
    {
        await using var signalled = changes.GetAsyncEnumerator(ct);
        while (now || await signalled.MoveNextAsync())
        {
            now = false;
            var (entries, head) = log.Since(at);
            foreach (var entry in entries)
            {
                if (gaps && log.GapAfter != 0 && entry.Sequence > log.GapAfter)
                {
                    yield return Resumable.Reset;
                    yield break;
                }
                if (log.Slow > TimeSpan.Zero)
                {
                    await Task.Delay(log.Slow, ct);
                }
                yield return entry;
            }
            at = head;
            yield return Resumable.At(head.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }
}
