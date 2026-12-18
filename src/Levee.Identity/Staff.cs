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
            ?? throw new OperationRefusedException(Error.Conflict(LeveeErrors.Conflict, StaffChecks.RevokeHeld.Format(context.Descriptor.Name, id)));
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
internal sealed class PostgresStaffStore(DbContext db, IAmbientTransaction ambient, CurrentOperation current) : IStaffStore
{
    private string Schema => db.LeveeSchemaName();

    public async Task<Guid?> MatchAsync(string subject, IReadOnlyList<string> addresses, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid?>(FormattableStringFactory.Create(
            $"select {Schema}.levee_staff_match({{0}}, {{1}}) as \"Value\"", subject, (object)addresses.ToArray())).SingleAsync(ct);

    public Task<bool> LiveAsync(Guid id, string subject, CancellationToken ct) =>
        db.Database.SqlQuery<bool>(FormattableStringFactory.Create($"select {Schema}.levee_staff_live({{0}}, {{1}}) as \"Value\"", id, subject)).SingleAsync(ct);

    public Task<bool> HoldAsync(Guid id, string subject, CancellationToken ct) =>
        StaffLocks.SentAsync(ambient, current, () => HeldAsync(id, subject, ct), ct);

    private async Task<bool> HeldAsync(Guid id, string subject, CancellationToken ct)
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
internal sealed class PostgresStaffApprovals(DbContext db, IAmbientTransaction ambient, CurrentOperation current) : IStaffApprovals
{
    private string Schema => db.LeveeSchemaName();

    public Task<bool> HeldAsync(string subject, CancellationToken ct) =>
        db.Database.SqlQuery<bool>(FormattableStringFactory.Create($"select {Schema}.levee_staff_approval_held({{0}}) as \"Value\"", subject)).SingleAsync(ct);

    public Task<Guid?> AskAsync(StaffApproval asked, CancellationToken ct) =>
        db.Database.SqlQuery<Guid?>(FormattableStringFactory.Create(
            $"select {Schema}.levee_staff_approval_ask({{0}}, {{1}}, {{2}}, {{3}}, {{4}}, {{5}}, {{6}}, {{7}}, {{8}}::jsonb) as \"Value\"",
            asked.Id, asked.Subject, (object?)asked.Client ?? DBNull.Value, (object?)asked.Consent ?? DBNull.Value, (object?)asked.Grant ?? DBNull.Value,
            asked.Operation, asked.Scope, asked.Hash, asked.Input)).SingleAsync(ct);

    public async Task<IReadOnlyList<StaffApproval>> PendingAsync(string subject, CancellationToken ct) =>
        [.. (await db.Database.SqlQuery<PendingRow>(FormattableStringFactory.Create(
                $"select id as \"Id\", subject as \"Subject\", client as \"Client\", consent as \"Consent\", operation as \"Operation\", scope as \"Scope\", "
                + $"hash as \"Hash\", input as \"Input\", asked_at as \"AskedAt\" from {Schema}.levee_staff_approval_pending({{0}})", subject)).ToListAsync(ct))
            .Select(r => new StaffApproval(r.Id, r.Subject, r.Client, r.Consent, null, r.Operation, r.Scope, r.Hash, r.Input, r.AskedAt))];

    public Task<bool> ApproveAsync(Guid id, string subject, CancellationToken ct) =>
        db.Database.SqlQuery<bool>(FormattableStringFactory.Create($"select {Schema}.levee_staff_approval_approve({{0}}, {{1}}) as \"Value\"", id, subject)).SingleAsync(ct);

    public Task<bool> SpendAsync(StaffApproval call, CancellationToken ct) => StaffLocks.SentAsync(ambient, current, () => SpentAsync(call, ct), ct);

    private async Task<bool> SpentAsync(StaffApproval call, CancellationToken ct)
    {
        var (connection, transaction) = ambient.Current ?? throw new InvalidOperationException("An approval is spent inside the call it approves.");
        await using var spend = connection.CreateCommand();
        spend.Transaction = transaction;
        spend.CommandText = $"select {Schema}.levee_staff_approval_spend($1, $2, $3, $4, $5, $6, $7, $8::jsonb)";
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
/// The locks staff standing is held by, as a call sent from inside another takes them: never waiting. Its sender, which may hold
/// what it would wait on (a grant it revoked), waits on it in-process, where Postgres sees no cycle; refused as contention instead.
/// </summary>
internal static class StaffLocks
{
    public static Task<T> SentAsync<T>(IAmbientTransaction ambient, CurrentOperation current, Func<Task<T>> run, CancellationToken ct) =>
        current.Context?.SentBy is null ? run() : NoWaitAsync(ambient, run, ct);

    /// <summary>What <paramref name="run"/> locks, in the ambient transaction, taken without waiting; its own lock wait kept for the rest.</summary>
    public static async Task<T> NoWaitAsync<T>(IAmbientTransaction ambient, Func<Task<T>> run, CancellationToken ct)
    {
        var (connection, transaction) = ambient.Current ?? throw new InvalidOperationException("Staff standing is held inside a unit of work.");
        string wait;
        await using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "select current_setting('lock_timeout')";
            wait = (string)(await read.ExecuteScalarAsync(ct))!;
        }
        // The least Postgres takes: 0 would wait forever.
        await SetAsync("1ms");
        var value = await run();
        await SetAsync(wait);
        return value;

        async Task SetAsync(string to)
        {
            await using var set = connection.CreateCommand();
            set.Transaction = transaction;
            set.CommandText = "select set_config('lock_timeout', $1, true)";
            var parameter = set.CreateParameter();
            parameter.Value = to;
            set.Parameters.Add(parameter);
            await set.ExecuteNonQueryAsync(ct);
        }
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
