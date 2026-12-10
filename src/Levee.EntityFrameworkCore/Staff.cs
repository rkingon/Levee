using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// Staff through Levee's functions, in the operation's own transaction: the platform's write grants and revokes, so a write
/// rolled back grants no one, and its read lists; the runtime role reaches the tables not at all.
/// </summary>
internal sealed class PostgresStaff<TContext>(TContext db, CurrentOperation current, LeveeOptions options) : IStaff
    where TContext : DbContext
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
        OfPlatform("revoke staff", write: true);
        return await db.Database.SqlQuery<bool>(FormattableStringFactory.Create($"select {Schema}.levee_staff_revoke({{0}}) as \"Value\"", id)).SingleAsync(ct);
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
        if (!options.StaffDeclared)
        {
            throw new InvalidOperationException(StaffChecks.Undeclared.Format(context.Descriptor.Name, what));
        }
        if (!context.Scope.Platform || (write && context.Scope.ReadOnly))
        {
            throw new InvalidOperationException(StaffChecks.OutsidePlatform.Format(context.Descriptor.Name, what,
                context.Scope.Platform ? "in a read, which commits nothing" : "in a scope",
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
internal sealed class PostgresStaffStore<TContext>(TContext db) : IStaffStore
    where TContext : DbContext
{
    private string Schema => db.LeveeSchemaName();

    public async Task<Guid?> MatchAsync(string subject, IReadOnlyList<string> addresses, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid?>(FormattableStringFactory.Create(
            $"select {Schema}.levee_staff_match({{0}}, {{1}}) as \"Value\"", subject, (object)addresses.ToArray())).SingleAsync(ct);

    public Task<bool> LiveAsync(Guid id, string subject, CancellationToken ct) =>
        db.Database.SqlQuery<bool>(FormattableStringFactory.Create($"select {Schema}.levee_staff_live({{0}}, {{1}}) as \"Value\"", id, subject)).SingleAsync(ct);
}
