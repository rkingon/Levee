using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// Each billed send's record and outcome, each committed in a unit of work of its own (a DI scope of its own, so a context and
/// a connection apart from the operation's), opened under the operation's scope and principal: its operation's rollback
/// never takes the record with it, and row-level security holds it to that scope.
/// </summary>
internal sealed partial class PostgresBilledSendLedger<TContext>(IServiceScopeFactory scopes, ILoggerFactory logs) : IBilledSendLedger
    where TContext : DbContext
{
    private readonly ILogger _log = logs.CreateLogger("Levee.Http");

    // Installations whose schema records billed sends, by connection and schema: once it does, it stays.
    private static readonly ConcurrentDictionary<string, bool> Installed = new(StringComparer.Ordinal);

    public async Task<Error?> SendingAsync(BilledSendStart send, ICallContext call, CancellationToken ct)
    {
        await using var owned = OwnedScope.Of(scopes, _log, $"{call.Descriptor.Name}'s billed send");
        var factory = owned.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();
        try
        {
            await using var unit = await factory.BeginAsync(call.Scope with { ReadOnly = false }, call.Principal, Unwitnessed.Instance, ct);
            var db = owned.ServiceProvider.GetRequiredService<TContext>();
            var schema = await SchemaAsync(db, send, ct);
            await db.Database.ExecuteSqlAsync(FormattableStringFactory.Create(
                $"select {schema}.levee_billed_send_begin({{0}}, {{1}}, {{2}}, {{3}}, {{4}}, {{5}})",
                send.Id, call.Scope.Key, call.Principal.Subject, call.Descriptor.Name, send.Provider, send.Action), ct);
            await unit.CommitAsync(ct);
            return null;
        }
        catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested) && factory.Classify(e) is { } refused)
        {
            return refused;
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031", Justification = "An outcome lost leaves its send unknown, logged; the vendor's answer stands.")]
    public async Task SentAsync(Guid id, BilledSendEnd end, ICallContext call)
    {
        try
        {
            await using var owned = OwnedScope.Of(scopes, _log, $"{call.Descriptor.Name}'s billed send");
            // The caller's cancellation doesn't reach it: a send cancelled mid-wire is the one whose outcome matters most.
            await using var unit = await owned.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>()
                .BeginAsync(call.Scope with { ReadOnly = false }, call.Principal, Unwitnessed.Instance, CancellationToken.None);
            var db = owned.ServiceProvider.GetRequiredService<TContext>();
            await db.Database.ExecuteSqlAsync(FormattableStringFactory.Create(
                $"select {Schema(db)}.levee_billed_send_end({{0}}, {{1}}, {{2}}, {{3}}, {{4}}, {{5}})",
                id, end.Outcome == BilledOutcome.Answered ? "answered" : "failed", end.Status, end.Failure, end.MayHaveReached, end.Attempts), CancellationToken.None);
            await unit.CommitAsync(CancellationToken.None);
        }
        catch (Exception e)
        {
            LogOutcomeLost(_log, e, id, call.Descriptor.Name);
        }
    }

    private static string Schema(DbContext db) => db.Model.FindEntityType(typeof(LeveeAuditRecord))?.GetSchema() ?? "public";

    /// <summary>
    /// The schema the record goes to, once it's known to have the writer: an installation from before 0.0.1-alpha.5.1 refuses
    /// the send, by name, until its owner upgrades it, rather than sending it unrecorded.
    /// </summary>
    private static async Task<string> SchemaAsync(DbContext db, BilledSendStart send, CancellationToken ct)
    {
        var schema = Schema(db);
        var installation = $"{db.Database.GetConnectionString()}|{schema}";
        if (!Installed.ContainsKey(installation))
        {
            var installed = await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
                $"select to_regprocedure('{schema}.levee_billed_send_begin(uuid, text, text, text, text, text)') is not null as \"Value\"")).SingleAsync(ct);
            _ = installed ? Installed.TryAdd(installation, true) : throw new InvalidOperationException(BilledSendChecks.NotInstalled.Format(send.Provider, send.Action, schema));
        }
        return schema;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Billed send {Send}'s outcome wasn't recorded (operation {Operation}): it reads as unknown, as if it may have reached the vendor")]
    private static partial void LogOutcomeLost(ILogger logger, Exception exception, Guid send, string operation);
}

/// <summary>The billed sends, read in the operation's own transaction, so row-level security holds them to its scope.</summary>
internal sealed class PostgresBilledSends<TContext>(TContext db) : IBilledSends
    where TContext : DbContext
{
    public async Task<IReadOnlyList<BilledSend>> ListAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var schema = db.Model.FindEntityType(typeof(LeveeAuditRecord))?.GetSchema() ?? "public";
        // Npgsql writes a timestamptz only from UTC.
        var rows = await db.Database.SqlQuery<Row>(FormattableStringFactory.Create($$"""
            select id as "Id", at as "At", provider as "Provider", action as "Action", operation as "Operation", subject as "Subject",
              outcome as "Outcome", status as "Status", failure as "Failure", may_have_reached as "MayHaveReached",
              (extract(epoch from ended_at - at) * 1000)::bigint as "ElapsedMs"
            from {{schema}}.{{LeveeSchema.BilledSendTable}}
            where at >= {0} and at < {1}
            order by at, id
            """, from.ToUniversalTime(), to.ToUniversalTime())).ToListAsync(ct);
        return [.. rows.Select(r => new BilledSend(r.Id, r.At, r.Provider, r.Action, r.Operation, r.Subject,
            r.Outcome switch { "answered" => BilledOutcome.Answered, "failed" => BilledOutcome.Failed, _ => BilledOutcome.Unknown },
            r.Status, r.Failure, r.Outcome is null || (r.MayHaveReached ?? true), r.ElapsedMs is { } ms ? TimeSpan.FromMilliseconds(ms) : null))];
    }

    internal sealed record Row(Guid Id, DateTimeOffset At, string Provider, string Action, string Operation, string Subject, string? Outcome, int? Status,
        string? Failure, bool? MayHaveReached, long? ElapsedMs);
}

internal static class BilledSendChecks
{
    public static readonly RunTimeCheck NotInstalled = new("Vendor calls",
        "{0} {1} is billed, and its send has nowhere to be recorded: {2}'s Levee schema is from before 0.0.1-alpha.5.1, so it's refused before anything is sent. "
        + "Fix: as the schema's owner, run LeveeSchema.Upgrade (UpgradeLeveeSchema in a migration), then the runtime role's grants (dotnet levee db grants).");
}
