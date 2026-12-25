using System.Runtime.CompilerServices;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Levee.Identity;

/// <summary>
/// Staff through Levee's functions, in the operation's own transaction: the platform's write grants and revokes, so a write
/// rolled back grants no one, and its read lists; the runtime role reaches the tables not at all.
/// </summary>
internal sealed class PostgresStaff(DbContext db, CurrentOperation current, StaffOptions options) : IStaff
{
    private string Schema => db.LeveeSchemaName();

    public Task<Result<StaffGrant>> GrantAsync(string address, CancellationToken ct)
    {
        var context = OfPlatform("grant staff", write: true);
        return Addresses.Canonical(address) is { } canonical
            ? GrantedAsync(context, StaffTarget.Address, canonical, ct)
            : Task.FromResult<Result<StaffGrant>>(Error.Validation(LeveeErrors.InvalidInput, "The address is neither an email address nor a phone number (+ and 8 to 15 digits)."));
    }

    public Task<Result<StaffGrant>> GrantDomainAsync(string domain, CancellationToken ct)
    {
        var context = OfPlatform("grant staff", write: true);
        return StaffText.Domain(domain) is { } canonical
            ? GrantedAsync(context, StaffTarget.Domain, canonical, ct)
            : Task.FromResult<Result<StaffGrant>>(Error.Validation(LeveeErrors.InvalidInput, "The domain isn't one an email address could be at (example.com)."));
    }

    private async Task<Result<StaffGrant>> GrantedAsync(OperationContext context, StaffTarget target, string to, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<GrantedRow>(FormattableStringFactory.Create(
            $"select id as \"Id\", granted_by as \"GrantedBy\", granted_at as \"GrantedAt\", subjects as \"Subjects\" from {Schema}.levee_staff_grant({{0}}, {{1}}, {{2}})",
            context.NewId(), target == StaffTarget.Address ? to : null, target == StaffTarget.Domain ? to : null)).ToListAsync(ct);
        return rows is [var row]
            ? new StaffGrant(row.Id, target, to, row.GrantedBy, row.GrantedAt, null, row.Subjects)
            : Error.Conflict(LeveeErrors.Taken, "The grant's id is already a grant's.");
    }

    public async Task<bool> RevokeAsync(Guid id, CancellationToken ct)
    {
        var context = OfPlatform("revoke staff", write: true);
        if (context.SentBy is null)
        {
            return await db.Database.SqlQuery<bool>(FormattableStringFactory.Create($"select {Schema}.levee_staff_revoke({{0}}) as \"Value\"", id)).SingleAsync(ct);
        }
        // Sent from inside a call, which waits on it in-process: a grant its sender holds would hold this forever, unseen by Postgres.
        return await db.Database.SqlQuery<bool?>(FormattableStringFactory.Create($"select {Schema}.levee_staff_revoke_now({{0}}) as \"Value\"", id)).SingleAsync(ct)
            ?? throw new OperationRefusedException(Error.Conflict(LeveeErrors.Conflict, StaffChecks.GrantHeld.Format(context.Descriptor.Name, id)));
    }

    public async Task<IReadOnlyList<StaffGrant>> ListAsync(CancellationToken ct)
    {
        var context = OfPlatform("list staff", write: false);
        // A grant's match is written as someone signs in, outside any operation, so no generation covers what this answers,
        // nor what any read it's part of answers.
        if (context.Descriptor.Cached is not null)
        {
            throw new InvalidOperationException(StaffChecks.ListCached.Format(context.Descriptor.Name));
        }
        context.ReadsBeyondEveryPartition();
        return [.. (await db.Database.SqlQuery<ListedRow>(FormattableStringFactory.Create(
                $"select id as \"Id\", address as \"Address\", domain as \"Domain\", granted_by as \"GrantedBy\", granted_at as \"GrantedAt\", "
                + $"revoked_at as \"RevokedAt\", subjects as \"Subjects\" from {Schema}.levee_staff_list()")).ToListAsync(ct))
            .Select(r => new StaffGrant(r.Id, r.Address is null ? StaffTarget.Domain : StaffTarget.Address, r.Address ?? r.Domain!, r.GrantedBy, r.GrantedAt,
                r.RevokedAt, r.Subjects))];
    }

    private OperationContext OfPlatform(string what, bool write)
    {
        var context = AmbientOperation.Current is OperationContext running && ReferenceEquals(running, current.Context)
            ? running
            : throw new InvalidOperationException(StaffChecks.OutsideHandler.Format(what));
        if (!options.Declared)
        {
            throw new InvalidOperationException(StaffChecks.Undeclared.Format(context.Descriptor.Name, what));
        }
        if (!context.Scope.Platform || (write && !context.DeclaresWrite))
        {
            throw new InvalidOperationException(StaffChecks.OutsidePlatform.Format(context.Descriptor.Name, what,
                context.Scope.Platform ? "without declaring a write" : "in a scope",
                write ? "grant and revoke staff in the platform's write (Platform = true, Effects = Effects.Write)" : "list staff from the platform's operation (Platform = true)"));
        }
        return context;
    }

    private sealed class GrantedRow
    {
        public Guid Id { get; init; }
        public string GrantedBy { get; init; } = "";
        public DateTimeOffset GrantedAt { get; init; }
        public string[] Subjects { get; init; } = [];
    }

    private sealed class ListedRow
    {
        public Guid Id { get; init; }
        public string? Address { get; init; }
        public string? Domain { get; init; }
        public string GrantedBy { get; init; } = "";
        public DateTimeOffset GrantedAt { get; init; }
        public DateTimeOffset? RevokedAt { get; init; }
        public string[] Subjects { get; init; } = [];
    }
}

/// <summary>Levee's staff unit's match of a signing-in person and its check of a staff token's grant.</summary>
internal sealed class PostgresStaffStore(DbContext db, IAmbientTransaction ambient) : IStaffStore
{
    private string Schema => db.LeveeSchemaName();

    public async Task<Guid?> MatchAsync(string subject, IReadOnlyList<string> addresses, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid?>(FormattableStringFactory.Create(
            $"select {Schema}.levee_staff_match({{0}}, {{1}}) as \"Value\"", subject, (object)addresses.ToArray())).SingleAsync(ct);

    public Task<bool> AdmitsAsync(IReadOnlyList<string> addresses, CancellationToken ct) =>
        db.Database.SqlQuery<bool>(FormattableStringFactory.Create($"select {Schema}.levee_staff_admits({{0}}) as \"Value\"", (object)addresses.ToArray())).SingleAsync(ct);

    public Task<bool> LiveAsync(Guid id, string subject, CancellationToken ct) =>
        db.Database.SqlQuery<bool>(FormattableStringFactory.Create($"select {Schema}.levee_staff_live({{0}}, {{1}}) as \"Value\"", id, subject)).SingleAsync(ct);

    public async Task<bool> HoldAsync(Guid id, string subject, CancellationToken ct)
    {
        var (connection, transaction) = ambient.Current ?? throw new InvalidOperationException("A staff grant is held inside the call that spends under it.");
        await using var hold = connection.CreateCommand();
        hold.Transaction = transaction;
        hold.CommandText = $"select {Schema}.levee_staff_hold($1, $2)";
        foreach (var (value, type) in new (object, System.Data.DbType)[] { (id, System.Data.DbType.Guid), (subject, System.Data.DbType.String) })
        {
            var parameter = hold.CreateParameter();
            parameter.Value = value;
            parameter.DbType = type;
            hold.Parameters.Add(parameter);
        }
        return await hold.ExecuteScalarAsync(ct) is true;
    }
}

/// <summary>
/// Levee's staff unit's approvals of destructive calls: asked for, listed and approved in a platform unit of its own as the system
/// subject that matches staff; spent through the approved call's own transaction, as its caller.
/// </summary>
internal sealed class PostgresStaffApprovals(DbContext db, IAmbientTransaction ambient) : IStaffApprovals
{
    private string Schema => db.LeveeSchemaName();

    public Task<bool> HeldAsync(string subject, CancellationToken ct) =>
        db.Database.SqlQuery<bool>(FormattableStringFactory.Create($"select {Schema}.levee_staff_approval_held({{0}}) as \"Value\"", subject)).SingleAsync(ct);

    public Task<Guid?> AskAsync(StaffApproval asked, CancellationToken ct) =>
        db.Database.SqlQuery<Guid?>(FormattableStringFactory.Create(
            $"select {Schema}.levee_staff_approval_keep({{0}}, {{1}}, {{2}}, {{3}}, {{4}}, {{5}}, {{6}}, {{7}}, {{8}}::jsonb) as \"Value\"",
            asked.Id, asked.Subject, (object?)asked.Client ?? DBNull.Value, (object?)asked.Consent ?? DBNull.Value, (object?)asked.Grant ?? DBNull.Value,
            asked.Operation, asked.Scope, asked.Hash, asked.Input)).SingleAsync(ct);

    public async Task<IReadOnlyList<StaffApproval>> PendingAsync(string subject, CancellationToken ct) =>
        [.. (await db.Database.SqlQuery<PendingRow>(FormattableStringFactory.Create(
                $"select id as \"Id\", subject as \"Subject\", client as \"Client\", consent as \"Consent\", operation as \"Operation\", scope as \"Scope\", "
                + $"hash as \"Hash\", input as \"Input\", asked_at as \"AskedAt\" from {Schema}.levee_staff_approval_pending({{0}})", subject)).ToListAsync(ct))
            .Select(r => new StaffApproval(r.Id, r.Subject, r.Client, r.Consent, null, r.Operation, r.Scope, r.Hash, r.Input, r.AskedAt))];

    public Task<bool> ApproveAsync(Guid id, string subject, CancellationToken ct) =>
        db.Database.SqlQuery<bool>(FormattableStringFactory.Create($"select {Schema}.levee_staff_approval_approve({{0}}, {{1}}) as \"Value\"", id, subject)).SingleAsync(ct);

    public async Task<bool> SpendAsync(StaffApproval call, CancellationToken ct)
    {
        var (connection, transaction) = ambient.Current ?? throw new InvalidOperationException("An approval is spent inside the call it approves.");
        await using var spend = connection.CreateCommand();
        spend.Transaction = transaction;
        spend.CommandText = $"select {Schema}.levee_staff_approval_take($1, $2, $3, $4, $5, $6, $7, $8::jsonb)";
        foreach (var (value, type) in new (object?, System.Data.DbType)[]
        {
            (call.Subject, System.Data.DbType.String), (call.Client, System.Data.DbType.String), (call.Consent, System.Data.DbType.String),
            (call.Grant, System.Data.DbType.Guid), (call.Operation, System.Data.DbType.String), (call.Scope, System.Data.DbType.String),
            (call.Hash, System.Data.DbType.String), (call.Input, System.Data.DbType.String),
        })
        {
            var parameter = spend.CreateParameter();
            parameter.Value = value ?? DBNull.Value;
            parameter.DbType = type;
            spend.Parameters.Add(parameter);
        }
        return await spend.ExecuteScalarAsync(ct) is true;
    }

    private sealed class PendingRow
    {
        public Guid Id { get; init; }
        public string Subject { get; init; } = "";
        public string? Client { get; init; }
        public string? Consent { get; init; }
        public string Operation { get; init; } = "";
        public string Scope { get; init; } = "";
        public string Hash { get; init; } = "";
        public string Input { get; init; } = "";
        public DateTimeOffset AskedAt { get; init; }
    }
}

/// <summary>
/// A staff connection's row (<see cref="IdentityModuleSchema.ConnectionTable"/>), in the transaction of the unit asking: kept as
/// its consent is made, held by a call spending under it, and ended before its consent is revoked.
/// </summary>
internal sealed class PostgresStaffConnections(DbContext db)
{
    private string Schema => db.LeveeSchemaName();

    /// <summary>The connection as its consent was granted, by Levee's staff unit.</summary>
    public Task KeepAsync(string consent, string subject, string client, Guid grant, string resource, DateTimeOffset signedIn, DateTimeOffset deadline,
        TimeSpan duration, bool refreshes, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync(FormattableStringFactory.Create(
            $"select {Schema}.levee_staff_connection_keep({{0}}, {{1}}, {{2}}, {{3}}, {{4}}, {{5}}, {{6}}, {{7}}, {{8}})",
            consent, subject, client, grant, resource, signedIn.ToUniversalTime(), deadline.ToUniversalTime(), (long)duration.TotalSeconds, refreshes), ct);

    /// <summary>
    /// <paramref name="subject"/>'s connection <paramref name="consent"/>, and its grant, held for share to the transaction's end:
    /// what it was granted, its client, grant and resource; null where it or its grant has ended, and nothing held.
    /// </summary>
    public async Task<HeldConnection?> HoldAsync(string consent, string subject, CancellationToken ct) =>
        (await db.Database.SqlQuery<HeldConnection>(FormattableStringFactory.Create(
            $"select client as \"Client\", grant_id as \"Grant\", resource as \"Resource\", signed_in as \"SignedIn\", deadline as \"Deadline\", "
            + $"duration_seconds as \"DurationSeconds\", refreshes as \"Refreshes\" from {Schema}.levee_staff_connection_hold({{0}}, {{1}})", consent, subject))
            .ToListAsync(ct)).SingleOrDefault();

    /// <summary>Every connection made through <paramref name="client"/> ended, by Levee's staff unit, as the client is forgotten.</summary>
    public Task<int> EndClientAsync(string client, CancellationToken ct) =>
        db.Database.SqlQuery<int>(FormattableStringFactory.Create($"select {Schema}.levee_staff_connection_end_client({{0}}) as \"Value\"", client)).SingleAsync(ct);

    /// <summary>Whether <paramref name="subject"/>'s connection <paramref name="consent"/> under <paramref name="grant"/> still stands, as its tokens are used.</summary>
    public Task<bool> LiveAsync(string consent, string subject, Guid grant, CancellationToken ct) =>
        db.Database.SqlQuery<bool>(FormattableStringFactory.Create($"select {Schema}.levee_staff_connection_live({{0}}, {{1}}, {{2}}) as \"Value\"", consent, subject, grant))
            .SingleAsync(ct);

    /// <summary>
    /// Ended by Levee's staff unit, waiting for each call holding it at most <paramref name="wait"/> (null: until it ends); true
    /// where this ended it. A wait run out throws, as Postgres's lock timeout, the unit to roll back.
    /// </summary>
    public async Task<bool> EndAsync(string consent, TimeSpan? wait, CancellationToken ct)
    {
        if (wait is { } most)
        {
            // The least Postgres takes is a millisecond: 0 would wait forever.
            await db.Database.ExecuteSqlAsync(FormattableStringFactory.Create(StaffLocks.Bound, $"{Math.Max(1, (int)most.TotalMilliseconds)}ms"), ct);
        }
        return await db.Database.SqlQuery<bool>(FormattableStringFactory.Create($"select {Schema}.levee_staff_connection_end({{0}}) as \"Value\"", consent)).SingleAsync(ct);
    }
}

/// <summary>A staff connection as a call holds it: what its consent was granted.</summary>
internal sealed class HeldConnection
{
    public string Client { get; init; } = "";
    public Guid Grant { get; init; }
    public string Resource { get; init; } = "";
    public DateTimeOffset SignedIn { get; init; }
    public DateTimeOffset Deadline { get; init; }
    public long DurationSeconds { get; init; }
    public bool Refreshes { get; init; }
}

/// <summary>
/// The waits of a unit Levee's staff unit opens from inside a call: at most 5 seconds each, as a call's sent from inside another
/// are, since the call it's opened from waits on it in-process, where Postgres sees no cycle.
/// </summary>
internal static class StaffLocks
{
    /// <summary>The transaction's lock wait set to {0}, or kept where the session's own is shorter.</summary>
    public const string Bound = """
        select set_config('lock_timeout', case when current_setting('lock_timeout')::interval = interval '0'
          or current_setting('lock_timeout')::interval > {0}::interval then {0} else current_setting('lock_timeout') end, true)
        """;

    public static async Task BoundAsync(IAmbientTransaction ambient, CancellationToken ct)
    {
        var (connection, transaction) = ambient.Current ?? throw new InvalidOperationException("A staff unit's waits are bounded inside it.");
        await using var bound = connection.CreateCommand();
        bound.Transaction = transaction;
        bound.CommandText = Bound.Replace("{0}", "$1", StringComparison.Ordinal);
        var parameter = bound.CreateParameter();
        parameter.Value = "5s";
        bound.Parameters.Add(parameter);
        await bound.ExecuteNonQueryAsync(ct);
    }
}

internal static class StaffText
{
    /// <summary>The system subject whose platform unit alone matches staff and checks a staff token's grant.</summary>
    public const string Matcher = "levee.staff";

    /// <summary>An email domain as a grant and an address's are compared: upper-cased, a leading <c>@</c> dropped; null for none.</summary>
    public static string? Domain(string? domain)
    {
        var trimmed = domain?.Trim().TrimStart('@');
        return !string.IsNullOrEmpty(trimmed) && trimmed.Length <= 253 && trimmed.Contains('.', StringComparison.Ordinal)
            && !trimmed.StartsWith('.') && !trimmed.EndsWith('.') && !trimmed.Contains("..", StringComparison.Ordinal)
            && trimmed.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-')
            ? trimmed.ToUpperInvariant()
            : null;
    }
}
