using System.Text.Json;
using Levee.Admin;
using Levee.EntityFrameworkCore;
using Levee.Events;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// Staff's read of the audit and the drains as the app's own role: one scope's records (or a parent's level's, or the
/// platform's own) in a window, a page at a time, every holder's, with the names of the events each tracked and never its input;
/// each drain's place, what it rejected (never why) and a rejection asked of it again.
/// </summary>
public sealed class StaffAdminAuditTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    public void Dispose() => _logs.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly StaffMember Staff = new("ops@platform.test", "session-1");

    private readonly Logs _logs = new();

    /// <summary>What the Host logged of a refusal it answered as its own failure: a bug's message, with its fix.</summary>
    private string Logged() => string.Join("\n", _logs.Entries.Select(e => e.Exception?.Message).OfType<string>());

    private IHost Build()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.AddProvider(_logs);
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(null).AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, StaffAdminAccess>();
        builder.Services.AddScoped<IApprovals, ApproveAll>();
        return builder.Build();
    }

    private async Task<T> SendAsync<T>(IHost host, IOperation<T> operation)
    {
        var sent = await host.Services.GetRequiredService<Dispatcher>().SendAsync(operation, Staff, Ct);
        Assert.True(sent.IsSuccess, $"{sent.Error?.Message}\n{Logged()}");
        return sent.Value;
    }

    private static readonly DateTimeOffset At = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    /// <summary>A write's record as the audit's writer leaves it, at <paramref name="at"/>, its input worth hiding.</summary>
    private async Task<Guid> RecordedAsync(string? scope, DateTimeOffset at, string? parent = null, string? holder = null, string? events = null,
        string operation = "notes.create", string client = "claude-desktop")
    {
        var id = Guid.CreateVersion7(at);
        await postgres.ExecuteAsync($$"""
            insert into levee_audit (id, at, scope, subject, operation, input, subject_kind, entry, credential, client, events, parent, holder)
              values ('{{id}}', '{{at:O}}', {{Text(scope)}}, 'ada', '{{operation}}', '{"text": "sk_live_INPUT"}', 'person', 'http', 'api_key', '{{client}}',
                {{(events is null ? "null" : $"'{events}'")}}, {{Text(parent)}}, {{Text(holder)}})
            """);
        return id;
    }

    private static string Text(string? value) => value is null ? "null" : $"'{value}'";

    private static List<JsonElement> Rows(string json) => [.. JsonDocument.Parse(json).RootElement.EnumerateArray()];

    [Fact]
    public async Task Staff_read_one_scopes_records_in_a_window_every_holders_a_page_at_a_time_and_never_their_input()
    {
        using var host = Build();
        var tenant = $"t{Guid.NewGuid():N}";
        var first = await RecordedAsync(tenant, At);
        var tied = new[] { await RecordedAsync(tenant, At.AddMinutes(1)), await RecordedAsync(tenant, At.AddMinutes(1), holder: "h1") };
        var tracked = await RecordedAsync(tenant, At.AddMinutes(2), events: """[{"event": "Note Shared", "properties": {"to": "sk_live_PROPERTY"}}, {"event": "Note Pinned", "properties": {}}]""");
        await RecordedAsync(tenant, At.AddDays(40));
        await RecordedAsync($"t{Guid.NewGuid():N}", At);

        var first1 = await SendAsync(host, new QueryAudit(At, At.AddDays(1), Scope: tenant, Take: 2));
        var page1 = JsonSerializer.Serialize(first1.Records);
        var page2 = JsonSerializer.Serialize((await SendAsync(host, new QueryAudit(At, At.AddDays(1), Scope: tenant, Before: first1.Next, Take: 2))).Records);

        // Postgres orders uuids by their bytes, as their text sorts.
        var byText = tied.OrderBy(g => g.ToString(), StringComparer.Ordinal).ToArray();
        Assert.Equal([tracked, byText[1]], Rows(page1).Select(r => r.GetProperty("Id").GetGuid()));
        Assert.Equal([byText[0], first], Rows(page2).Select(r => r.GetProperty("Id").GetGuid()));
        Assert.Equal(["Note Shared", "Note Pinned"], Rows(page1)[0].GetProperty("Events").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("api_key", Rows(page1)[0].GetProperty("CredentialKind").GetString());
        Assert.Equal("claude-desktop", Rows(page1)[0].GetProperty("Client").GetString());
        foreach (var page in new[] { page1, page2 })
        {
            Assert.DoesNotContain("sk_live_", page, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A client is read as the audit recorded it whenever the provider would take it as an id: a registered id, or a metadata
    /// document's URL, its path in any script; one that reads other than it's written (a direction override) is read as none.
    /// </summary>
    [Fact]
    public async Task A_client_is_read_as_the_audit_recorded_it_a_metadata_documents_url_a_registered_id_and_an_apps_own_up_to_the_audits_bound()
    {
        using var host = Build();
        var tenant = $"t{Guid.NewGuid():N}";
        await RecordedAsync(tenant, At, client: "https://client.example/mcp/client.json");
        await RecordedAsync(tenant, At.AddMinutes(1), client: "lvs_ABCDEFGH");
        await RecordedAsync(tenant, At.AddMinutes(2), client: "https://client.example/mcp/клиент.json");
        await RecordedAsync(tenant, At.AddMinutes(3), client: "https://client.example/mcp/\u202Enosj.tneilc");
        // An app's own delegate names its client without the provider's bound: the audit shows one as long as it always has.
        var appsOwn = $"acme-agent-{new string('a', 150 - "acme-agent-".Length)}";
        await RecordedAsync(tenant, At.AddMinutes(4), client: appsOwn);
        await RecordedAsync(tenant, At.AddMinutes(5), client: new string('b', 201));

        var read = JsonSerializer.Serialize((await SendAsync(host, new QueryAudit(At, At.AddDays(1), Scope: tenant))).Records);

        Assert.Equal([null, appsOwn, null, "https://client.example/mcp/клиент.json", "lvs_ABCDEFGH", "https://client.example/mcp/client.json"],
            Rows(read).Select(r => r.GetProperty("Client").GetString()));
    }

    [Fact]
    public async Task A_parents_level_and_the_platforms_own_are_read_apart_from_each_other_and_any_scope()
    {
        using var host = Build();
        var (org1, org2) = ($"o{Guid.NewGuid():N}", $"o{Guid.NewGuid():N}");
        var at = DateTimeOffset.UtcNow.AddMinutes(-5);
        var ofOrg1 = await RecordedAsync(null, at, parent: org1);
        var ofOrg2 = await RecordedAsync(null, at, parent: org2);
        var platforms = await RecordedAsync(null, at, operation: $"platform.probe_{Guid.NewGuid():N}");

        var byOrg1 = Rows(JsonSerializer.Serialize((await SendAsync(host, new QueryAudit(at.AddMinutes(-1), at.AddMinutes(1), Parent: org1, Take: 100))).Records));
        var platform = Rows(JsonSerializer.Serialize((await SendAsync(host, new QueryAudit(at.AddMinutes(-1), at.AddMinutes(1), Take: 100))).Records));

        Assert.Equal([ofOrg1], byOrg1.Select(r => r.GetProperty("Id").GetGuid()));
        Assert.Contains(platforms, platform.Select(r => r.GetProperty("Id").GetGuid()));
        Assert.DoesNotContain(ofOrg1, platform.Select(r => r.GetProperty("Id").GetGuid()));
        Assert.DoesNotContain(ofOrg2, platform.Select(r => r.GetProperty("Id").GetGuid()));
    }

    [Fact]
    public async Task An_audit_query_reads_one_bucket_and_a_bounded_window_or_none()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var both = await dispatcher.SendAsync(new QueryAudit(At, At.AddDays(1), Scope: "t1", Parent: "o1"), Staff, Ct);
        var long_ = await dispatcher.SendAsync(new QueryAudit(At, At.AddDays(32), Scope: "t1"), Staff, Ct);
        var backwards = await dispatcher.SendAsync(new QueryAudit(At, At, Scope: "t1"), Staff, Ct);
        var forged = await dispatcher.SendAsync(new QueryAudit(At, At.AddDays(1), Scope: "t1", Before: "not-a-cursor"), Staff, Ct);
        var overflowing = await dispatcher.SendAsync(new ListRejectedEvents(Before: "1.2147483647:x"), Staff, Ct);

        Assert.All(new[] { both.Error, long_.Error, backwards.Error, forged.Error, overflowing.Error }, e => Assert.Equal(LeveeErrors.InvalidInput, e?.Code));
    }

    [Fact]
    public async Task Two_drains_rejecting_one_event_at_once_are_each_on_a_page()
    {
        using var host = Build();
        var (a, b) = ($"d{Guid.NewGuid():N}", $"d{Guid.NewGuid():N}");
        var at = DateTimeOffset.UtcNow.AddYears(1);
        foreach (var drain in new[] { a, b })
        {
            await postgres.ExecuteAsync($"""
                insert into levee_event_rejected (drain, event_id, source, reason, at, event)
                  values ('{drain}', 'e-shared', 'committed', 'no', '{at:O}', jsonb_build_object('event', 'Note Shared'))
                """);
        }

        var first = await SendAsync(host, new ListRejectedEvents(Take: 1));
        var second = await SendAsync(host, new ListRejectedEvents(Before: first.Next, Take: 1));

        Assert.Equal(new[] { a, b }.Order(StringComparer.Ordinal).Reverse(), first.Events.Concat(second.Events).Select(e => e.Drain));
    }

    [Fact]
    public async Task Staff_see_each_drains_place_what_it_rejected_never_why_and_ask_a_rejection_again()
    {
        using var host = Build();
        var (drained, passing, unread) = ($"d{Guid.NewGuid():N}", $"d{Guid.NewGuid():N}", $"d{Guid.NewGuid():N}");
        var record = await RecordedAsync($"t{Guid.NewGuid():N}", At, events: """[{"event": "Note Shared", "properties": {}}]""");
        // A drain past the record (its event drained), one mid-pass, one whose pass ended past everything.
        await postgres.ExecuteAsync($"""
            insert into levee_event_cursor (drain, txid, id) values ('{drained}', '1', '{record}');
            insert into levee_event_cursor (drain, txid, id, pass, pass_txid, pass_id, pass_pending_txid, pass_pending_id)
              values ('{passing}', '1', '00000000-0000-0000-0000-000000000000', txid_current_snapshot()::text::pg_snapshot, '1', '{record}', '2', '{record}');
            insert into levee_event_cursor (drain, txid, id) values ('{unread}', '5', 'ffffffff-ffff-ffff-ffff-ffffffffffff');
            insert into levee_event_rejected (drain, event_id, source, reason, event)
              values ('{drained}', '{record}:1', 'committed', 'the receiver said sk_live_REASON',
                jsonb_build_object('event', 'Note Shared', 'kind', 'custom', 'operation', 'notes.create', 'at', '2026-12-01T10:00:00Z', 'properties', jsonb_build_object('to', 'sk_live_PROPERTY')));
            """);

        var drains = Rows(JsonSerializer.Serialize(await SendAsync(host, new ListDrains())));
        var rejected = JsonSerializer.Serialize((await SendAsync(host, new ListRejectedEvents(drained))).Events);
        var asked = (await SendAsync(host, new ReplayRejectedEvent(drained, $"{record}:1"))).ToString();
        var again = (await SendAsync(host, new ReplayRejectedEvent(drained, $"{record}:1"))).ToString();
        var none = (await SendAsync(host, new ReplayRejectedEvent(drained, "nothing"))).ToString();

        JsonElement Of(string drain) => drains.Single(d => d.GetProperty("Drain").GetString() == drain);
        Assert.Equal((record, At), (Of(drained).GetProperty("At").GetGuid(), Of(drained).GetProperty("AtRecordedAt").GetDateTimeOffset()));
        Assert.Equal(1, Of(drained).GetProperty("Rejected").GetInt32());
        Assert.True(Of(passing).GetProperty("InFlight").GetBoolean());
        Assert.Equal(record, Of(passing).GetProperty("At").GetGuid());
        Assert.Equal(JsonValueKind.Null, Of(unread).GetProperty("At").ValueKind);
        Assert.Equal(JsonValueKind.Null, Of(unread).GetProperty("AtRecordedAt").ValueKind);
        Assert.Contains("Note Shared", rejected, StringComparison.Ordinal);
        Assert.DoesNotContain("sk_live_", rejected, StringComparison.Ordinal);
        Assert.Equal(("Requested", "Asked", "NotFound"), (asked, again, none));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_event_replay where drain = $1 and not pending", drained));
    }
}
