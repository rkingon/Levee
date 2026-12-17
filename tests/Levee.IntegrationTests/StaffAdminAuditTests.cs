using System.Text.Json;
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

    private static readonly SystemPrincipal Staff = new("ops");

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
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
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
        string operation = "notes.create")
    {
        var id = Guid.CreateVersion7(at);
        await postgres.ExecuteAsync($$"""
            insert into levee_audit (id, at, scope, subject, operation, input, subject_kind, entry, credential, client, events, parent, holder)
              values ('{{id}}', '{{at:O}}', {{Text(scope)}}, 'ada', '{{operation}}', '{"text": "sk_live_INPUT"}', 'person', 'http', 'api_key', 'claude-desktop',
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

        var page1 = await SendAsync(host, new ProbeAdminAudit(tenant, null, At, At.AddDays(1), null, null, 2));
        var last = Rows(page1)[^1];
        var page2 = await SendAsync(host, new ProbeAdminAudit(tenant, null, At, At.AddDays(1), last.GetProperty("At").GetDateTimeOffset(), last.GetProperty("Id").GetGuid(), 2));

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

    [Fact]
    public async Task A_parents_level_and_the_platforms_own_are_read_apart_from_each_other_and_any_scope()
    {
        using var host = Build();
        var (org1, org2) = ($"o{Guid.NewGuid():N}", $"o{Guid.NewGuid():N}");
        var at = DateTimeOffset.UtcNow.AddMinutes(-5);
        var ofOrg1 = await RecordedAsync(null, at, parent: org1);
        var ofOrg2 = await RecordedAsync(null, at, parent: org2);
        var platforms = await RecordedAsync(null, at, operation: $"platform.probe_{Guid.NewGuid():N}");

        var byOrg1 = Rows(await SendAsync(host, new ProbeAdminAudit(null, org1, at.AddMinutes(-1), at.AddMinutes(1), null, null, 100)));
        var platform = Rows(await SendAsync(host, new ProbeAdminAudit(null, null, at.AddMinutes(-1), at.AddMinutes(1), null, null, 100)));

        Assert.Equal([ofOrg1], byOrg1.Select(r => r.GetProperty("Id").GetGuid()));
        Assert.Contains(platforms, platform.Select(r => r.GetProperty("Id").GetGuid()));
        Assert.DoesNotContain(ofOrg1, platform.Select(r => r.GetProperty("Id").GetGuid()));
        Assert.DoesNotContain(ofOrg2, platform.Select(r => r.GetProperty("Id").GetGuid()));
    }

    [Fact]
    public async Task An_audit_read_not_reaching_every_holder_is_refused_as_a_bug()
    {
        using var host = Build();

        var refused = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ProbeAdminAuditOneHolder(), Staff, Ct);

        Assert.False(refused.IsSuccess);
        Assert.Contains("Holders = Holders.Any", Logged(), StringComparison.Ordinal);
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

        var drains = Rows(await SendAsync(host, new ProbeAdminDrains()));
        var rejected = await SendAsync(host, new ProbeAdminRejected(drained));
        var asked = await SendAsync(host, new ProbeAdminReplayRejected(drained, $"{record}:1"));
        var again = await SendAsync(host, new ProbeAdminReplayRejected(drained, $"{record}:1"));
        var none = await SendAsync(host, new ProbeAdminReplayRejected(drained, "nothing"));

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

[Operation("levee.probe.admin_audit", "system", Platform = true, Internal = true, Holders = Holders.Any)]
public sealed record ProbeAdminAudit(string? Scope, string? Parent, DateTimeOffset From, DateTimeOffset To, DateTimeOffset? BeforeAt, Guid? BeforeId, int Take)
    : IOperation<string>;

[Operation("levee.probe.admin_audit_one_holder", "system", Platform = true, Internal = true)]
public sealed record ProbeAdminAuditOneHolder : IOperation<string>;

[Operation("levee.probe.admin_drains", "system", Platform = true, Internal = true)]
public sealed record ProbeAdminDrains : IOperation<string>;

[Operation("levee.probe.admin_rejected", "system", Platform = true, Internal = true)]
public sealed record ProbeAdminRejected(string Drain) : IOperation<string>;

[Operation("levee.probe.admin_replay_rejected", "system", Platform = true, Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ProbeAdminReplayRejected(string Drain, string EventId) : IOperation<string>;

internal sealed class ProbeAdminAuditHandler(IAuditAdmin audit) : IOperationHandler<ProbeAdminAudit, string>
{
    public async Task<Result<string>> HandleAsync(ProbeAdminAudit operation, OperationContext context, CancellationToken ct) =>
        JsonSerializer.Serialize(await audit.QueryAsync(operation.Scope is not null ? AuditBucket.Scope : operation.Parent is not null ? AuditBucket.Parent : AuditBucket.Platform,
            operation.Scope ?? operation.Parent, operation.From, operation.To, null, null, operation.BeforeAt, operation.BeforeId, operation.Take, "levee.audit.query", ct));
}

internal sealed class ProbeAdminAuditOneHolderHandler(IAuditAdmin audit) : IOperationHandler<ProbeAdminAuditOneHolder, string>
{
    public async Task<Result<string>> HandleAsync(ProbeAdminAuditOneHolder operation, OperationContext context, CancellationToken ct) =>
        JsonSerializer.Serialize(await audit.QueryAsync(AuditBucket.Platform, null, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow, null, null, null, null, 10,
            "levee.audit.query", ct));
}

internal sealed class ProbeAdminDrainsHandler(EventsAdmin events) : IOperationHandler<ProbeAdminDrains, string>
{
    public async Task<Result<string>> HandleAsync(ProbeAdminDrains operation, OperationContext context, CancellationToken ct) =>
        JsonSerializer.Serialize(await events.DrainsAsync("levee.events.drains", ct));
}

internal sealed class ProbeAdminRejectedHandler(EventsAdmin events) : IOperationHandler<ProbeAdminRejected, string>
{
    public async Task<Result<string>> HandleAsync(ProbeAdminRejected operation, OperationContext context, CancellationToken ct) =>
        JsonSerializer.Serialize(await events.RejectedAsync(operation.Drain, null, null, 100, "levee.events.rejected", ct));
}

internal sealed class ProbeAdminReplayRejectedHandler(EventsAdmin events) : IOperationHandler<ProbeAdminReplayRejected, string>
{
    public async Task<Result<string>> HandleAsync(ProbeAdminReplayRejected operation, OperationContext context, CancellationToken ct) =>
        (await events.ReplayAsync(operation.Drain, operation.EventId, "levee.events.replay", ct)).ToString();
}
