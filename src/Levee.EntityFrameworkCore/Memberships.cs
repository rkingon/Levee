using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// Memberships through Levee's functions, in the operation's own transaction: the runtime role reaches the tables not at all,
/// so a partition's operation learns only its own partition's members, one at a parent's level only its parent's, and a member
/// only its own partitions and parents.
/// </summary>
internal sealed class PostgresMemberships<TContext>(TContext db, CurrentOperation current, LeveeOptions options, OperationCatalog catalog,
    ComposedModules? composed = null) : IMemberships
    where TContext : DbContext
{
    private string Schema => db.LeveeSchemaName();

    public async Task<IReadOnlyList<PartitionMember>> ListAsync(CancellationToken ct)
    {
        var context = InPartition("list members", write: false);
        return Members(await db.Database.SqlQuery<MemberRow>(FormattableStringFactory.Create(
            $"select subject as \"Subject\", declared_roles as \"Roles\", tenant_roles as \"Tenant\" from {Schema}.{(AtParent(context) ? "levee_parent_membership_list" : "levee_membership_list")}()")).ToListAsync(ct));
    }

    public async Task GrantAsync(string subject, IReadOnlyCollection<MembershipRole> roles, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        var requested = options.Roles.Requested(roles, nameof(roles));
        var context = InPartition($"grant {requested}", write: true);
        Declared(context, requested);
        var resolved = await TenantRoleResolution.ResolveAsync(db, options, requested, parent: null, ct);
        if (!resolved.IsSuccess)
        {
            throw new OperationRefusedException(resolved.Error);
        }
        if (CredentialLimits.Assigning(context, catalog, options, resolved.Value,
                AtParent(context) ? "a parent's membership reaches every partition under it" : "a membership reaches every mode of the partition", "make a member") is { } refused)
        {
            throw new OperationRefusedException(refused);
        }
        await db.Database.SqlQuery<int>(FormattableStringFactory.Create(
            $"select 1 as \"Value\" from {Schema}.{(AtParent(context) ? "levee_parent_membership_grant" : "levee_membership_grant")}({{0}}, {{1}}, {{2}}, {{3}})",
            subject, requested.DeclaredNames, requested.TenantIds, Top(context))).SingleAsync(ct);
    }

    public async Task<bool> RevokeAsync(string subject, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        var context = InPartition("revoke a membership", write: true);
        return await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
            $"select {Schema}.{(AtParent(context) ? "levee_parent_membership_revoke" : "levee_membership_revoke")}({{0}}, {{1}}) as \"Value\"",
            subject, Top(context))).SingleAsync(ct);
    }

    public async Task<IReadOnlyList<Membership>> MineAsync(CancellationToken ct)
    {
        var context = Running("list its own memberships");
        if (context.Principal is not IMemberPrincipal)
        {
            throw new InvalidOperationException(MembershipChecks.MineUnmembered.Format(context.Descriptor.Name, context.Principal.GetType().Name));
        }
        if (!context.Scope.Unscoped || context.Scope.Key is not null)
        {
            throw new InvalidOperationException(MembershipChecks.MineScoped.Format(context.Descriptor.Name));
        }
        // No generation covers every partition a member is in, so nothing keeps what this answers.
        if (context.Descriptor.Cached is not null)
        {
            throw new InvalidOperationException(MembershipChecks.MineCached.Format(context.Descriptor.Name));
        }
        context.ReadsBeyondEveryPartition();
        var partitions = await db.Database.SqlQuery<MineRow>(FormattableStringFactory.Create(
            $"select partition as \"Key\", declared_roles as \"Roles\", tenant_roles as \"Tenant\" from {Schema}.levee_membership_mine()")).ToListAsync(ct);
        var parents = await ParentMembership.InstalledAsync(db, Schema, ct)
            ? await db.Database.SqlQuery<MineRow>(FormattableStringFactory.Create(
                $"select parent as \"Key\", declared_roles as \"Roles\", tenant_roles as \"Tenant\" from {Schema}.levee_parent_membership_mine()")).ToListAsync(ct)
            : [];
        return [.. partitions.Select(p => new Membership(p.Key, options.Roles.Set(p.Roles, p.Tenant))),
            .. parents.Select(p => new Membership(p.Key, options.Roles.Set(p.Roles, p.Tenant)) { Level = ScopeLevel.Parent })];
    }

    public async Task FoundParentAsync(string parent, string subject, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parent);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        var context = Running("found a parent");
        if (!context.Scope.Platform || !context.DeclaresWrite)
        {
            throw new InvalidOperationException(MembershipChecks.FoundParentOutsidePlatform.Format(context.Descriptor.Name, parent, subject));
        }
        var top = Top(context);
        // Founding makes its subject the top role, as a grant of it would, so it holds to the same ceiling.
        if (ParentAdministration.Beyond(context, catalog, options, [new ResolvedRole(new DeclaredRole(top), top, options.Roles.GrantsOf(top))]) is { } refused)
        {
            throw new OperationRefusedException(refused);
        }
        await db.Database.SqlQuery<string>(FormattableStringFactory.Create(
            $"select {Schema}.levee_parent_membership_found({{0}}, {{1}}, {{2}}) as \"Value\"", parent, subject, top)).SingleAsync(ct);
    }

    public async Task<IReadOnlyList<PartitionMember>> ListAsync(string parent, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parent);
        await ParentAdministration.OpenAsync(db, Running("list a parent's members"), nameof(IMemberships), "list the members of", parent, write: false, ct);
        return Members(await db.Database.SqlQuery<MemberRow>(FormattableStringFactory.Create(
            $"select subject as \"Subject\", declared_roles as \"Roles\", tenant_roles as \"Tenant\" from {Schema}.levee_parent_membership_admin_list({{0}})", parent)).ToListAsync(ct));
    }

    public async Task<Result<Unit>> GrantAsync(string parent, string subject, IReadOnlyCollection<MembershipRole> roles, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parent);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        var requested = options.Roles.Requested(roles, nameof(roles));
        var context = await ParentAdministration.OpenAsync(db, Running($"grant {requested}"), nameof(IMemberships), "grant a membership of", parent, write: true, ct);
        Declared(context, requested);
        var top = Top(context);
        // Resolving a parent's role takes the parent's turn, held whatever it answers.
        context.HoldsParentTurn |= requested.TenantIds.Length > 0;
        var resolved = await TenantRoleResolution.ResolveAsync(db, options, requested, parent, ct);
        if (!resolved.IsSuccess)
        {
            return resolved.Error;
        }
        if (ParentAdministration.Beyond(context, catalog, options, resolved.Value) is { } refused)
        {
            return refused;
        }
        context.HoldsParentTurn = true;
        await db.Database.SqlQuery<int>(FormattableStringFactory.Create(
            $"select 1 as \"Value\" from {Schema}.levee_parent_membership_admin_grant({{0}}, {{1}}, {{2}}, {{3}}, {{4}})", parent, subject, requested.DeclaredNames, requested.TenantIds, top)).SingleAsync(ct);
        return Unit.Value;
    }

    public async Task<bool> RevokeAsync(string parent, string subject, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parent);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        var context = await ParentAdministration.OpenAsync(db, Running("revoke a membership"), nameof(IMemberships), "revoke a membership of", parent, write: true, ct);
        var top = Top(context);
        context.HoldsParentTurn = true;
        return await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
            $"select {Schema}.levee_parent_membership_admin_revoke({{0}}, {{1}}, {{2}}) as \"Value\"", parent, subject, top)).SingleAsync(ct);
    }

    public async Task<Result<Unit>> EndParentAsync(string parent, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parent);
        var running = Running("end a parent");
        var context = await ParentAdministration.OpenAsync(db, running, nameof(IMemberships), "end", parent, write: true, ct,
            (LeveeSchema.ParentEndFunctions(Schema), schema => PostgresChecks.ParentEndNotInstalled.Format(running.Descriptor.Name, parent, schema)));
        var top = Top(context);
        context.HoldsParentTurn = true;
        var ended = await db.Database.SqlQuery<EndRow>(FormattableStringFactory.Create(
            $"select o_refused as \"Refused\", o_detail as \"Detail\" from {Schema}.levee_parent_end({{0}}, {{1}})", parent, top)).SingleAsync(ct);
        return ended.Refused switch
        {
            null => Unit.Value,
            "receipts" => Error.Conflict(LeveeErrors.ParentHeld,
                $"The parent {parent} still has {ended.Detail} credential receipt(s) open for a client at it, which only the staff who asked may cancel, so nothing was ended. "
                + "Fix: they cancel it where they redeem it (the Host's Credentials page), or end the parent once it lapses."),
            _ => Error.Conflict(LeveeErrors.ParentHeld,
                $"Ending the parent {parent} would leave {ended.Detail} under it with no {top}: the parent's were its only ones, so nothing was ended. "
                + $"Fix: in the same write, before ending it, retire or move each (the app's row its declared parent column reads, flushed), or give each its own {top}."),
        };
    }

    public async Task<Result<Unit>> EndAsync(CancellationToken ct)
    {
        var context = Running("end the partition");
        if (!context.Descriptor.EndsPartition || !context.DeclaresWrite)
        {
            throw new InvalidOperationException(MembershipChecks.EndUndeclared.Format(context.Descriptor.Name));
        }
        if (context.Scope.Key is not { } key || context.Scope.Subscope is not null)
        {
            throw new InvalidOperationException(MembershipChecks.EndOutsidePartition.Format(context.Descriptor.Name,
                context.Scope.Key is null ? "outside any partition" : $"{context.Scope.Key}, a subscope of {context.Scope.Partition}",
                context.Scope.Key is null ? ", an IScopedOperation, or CallerScoped by a caller bound to it" : $", {context.Scope.Partition}"));
        }
        if (context.Principal is IScopedPrincipal { ScopeKey: var bound } && bound.Contains(WorkScope.PartitionSeparator, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(MembershipChecks.EndByHeld.Format(context.Descriptor.Name, context.Principal.GetType().Name, $"bound to the subscope {bound}"));
        }
        if (context.Scope.Holder is { } holder)
        {
            throw new InvalidOperationException(MembershipChecks.EndByHeld.Format(context.Descriptor.Name, context.Principal.GetType().Name, $"holding the holder {holder}"));
        }
        var ended = await db.Database.SqlQuery<EndRow>(FormattableStringFactory.Create(
            $"select o_refused as \"Refused\", o_detail as \"Detail\" from {Schema}.levee_partition_end()")).SingleAsync(ct);
        if (ended.Refused is { } refused)
        {
            return Error.Conflict(LeveeErrors.PartitionHeld, $"The partition {key} {refused}, so nothing was ended. {ended.Detail}");
        }
        // Its finish is the unit's, last before it commits: what the handler does after is the app's rows of it.
        ((PostgresUnitOfWork)Aggregates.SealingOf(db)!.Work).EndedPartition = key;
        return Unit.Value;
    }

    public async Task<ParentsPage> ParentsAsync(string? after, int limit, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, ParentsPage.Most);
        var context = Running("list the parents");
        if (!context.Scope.Platform)
        {
            throw new InvalidOperationException(MembershipChecks.DirectoryOutsidePlatform.Format(context.Descriptor.Name));
        }
        // A pending invitation expires with no write, and a partition moves under a parent by the app's, so no generation covers it.
        context.ReadsBeyondEveryPartition();
        var invitations = composed?.Provides<IInvitations>() == true;
        var functions = LeveeSchema.ParentDirectoryFunctions(Schema).Concat(invitations ? LeveeSchema.InvitationDirectoryFunctions(Schema) : []).ToArray();
        if (!await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
            $"select bool_and(coalesce(has_function_privilege(to_regprocedure(f), 'execute'), false)) as \"Value\" from unnest({{0}}::text[]) f",
            (object)functions)).SingleAsync(ct))
        {
            throw new InvalidOperationException(PostgresChecks.DirectoryNotInstalled.Format(context.Descriptor.Name, Schema));
        }
        // One statement, so one snapshot: an invitation accepted between two reads would list its parent twice or not at all. A
        // key past the page's last says there's another page.
        var sql = $$"""
            with keys as (
              select k.parent from {{Schema}}.levee_parent_directory_keys({0}, {1}) k
            """ + (invitations ? $$"""

              union select k.parent from {{Schema}}.levee_parent_invitation_directory_keys({0}, {1}) k
            """ : "") + $$"""

            ), page as (select k.parent from keys k order by k.parent limit {1})
            select d.parent as "Parent", d.members as "Members", d.owners as "Owners", d.partitions as "Partitions",
              {{(invitations ? "i.pending" : "null::integer")}} as "Pending"
            from {{Schema}}.levee_parent_directory(array(select p.parent from page p), {2}) d
            """ + (invitations ? $$"""

            left join {{Schema}}.levee_parent_invitation_directory(array(select p.parent from page p)) i on i.parent = d.parent
            """ : "") + """

            order by d.parent
            """;
        var rows = await db.Database.SqlQuery<DirectoryRow>(FormattableStringFactory.Create(sql, after, limit + 1, Top(context))).ToListAsync(ct);
        return new ParentsPage(
            [.. rows.Take(limit).Select(r => new ParentListing(r.Parent, r.Members, r.Owners, r.Partitions) { PendingInvitations = r.Pending })],
            rows.Count > limit ? rows[limit - 1].Parent : null);
    }

    private static bool AtParent(OperationContext context) => context.Scope.Parent is not null;

    private IReadOnlyList<PartitionMember> Members(List<MemberRow> rows) => [.. rows.Select(r => new PartitionMember(r.Subject, options.Roles.Set(r.Roles, r.Tenant)))];

    /// <summary>Refuses a set naming a role no declaration names, which would grant nothing.</summary>
    private void Declared(OperationContext context, RoleSet requested)
    {
        if (options.Roles.Undeclared(requested) is { } undeclared)
        {
            throw new InvalidOperationException(MembershipChecks.UndeclaredRole.Format(context.Descriptor.Name, undeclared, string.Join(", ", options.Roles.Names)));
        }
    }

    private OperationContext InPartition(string what, bool write)
    {
        var context = Running(what);
        if ((context.Scope.Key is null && context.Scope.Parent is null) || (write && !context.DeclaresWrite))
        {
            throw new InvalidOperationException(MembershipChecks.OutsidePartition.Format(context.Descriptor.Name, what,
                context.Scope.Key is null && context.Scope.Parent is null ? "in no partition" : "without declaring a write",
                write ? "change memberships in a partition's write (IScopedOperation, Effects.Write), or an organization's in a member's write at its level (Level = ScopeLevel.Parent, IParentScopedOperation)"
                    : "list members from an operation in the partition (IScopedOperation), or an organization's from a member's operation at its level (Level = ScopeLevel.Parent, IParentScopedOperation)"));
        }
        if (write && context.Descriptor.Joins == Join.Invited)
        {
            throw new InvalidOperationException(MembershipChecks.ChangedByJoin.Format(context.Descriptor.Name, what));
        }
        return context;
    }

    private string Top(OperationContext context) => options.Roles.Top
        ?? throw new InvalidOperationException(MembershipChecks.Undeclared.Format(context.Descriptor.Name, context.Principal.GetType().Name));

    private OperationContext Running(string what) =>
        AmbientOperation.Current is OperationContext running && ReferenceEquals(running, current.Context)
            ? running
            : throw new InvalidOperationException(MembershipChecks.OutsideHandler.Format(what));

    private sealed class DirectoryRow
    {
        public string Parent { get; init; } = "";
        public int Members { get; init; }
        public string[] Owners { get; init; } = [];
        public int Partitions { get; init; }
        public int? Pending { get; init; }
    }

    private sealed class EndRow
    {
        public string? Refused { get; init; }
        public string? Detail { get; init; }
    }

    private sealed class MineRow
    {
        public string Key { get; init; } = "";
        public string[] Roles { get; init; } = [];
        public Guid[] Tenant { get; init; } = [];
    }

    private sealed class MemberRow
    {
        public string Subject { get; init; } = "";
        public string[] Roles { get; init; } = [];
        public Guid[] Tenant { get; init; } = [];
    }
}

/// <summary>
/// What every call naming a parent holds to before any SQL: the platform's operation, a write to change anything, sent from no
/// other operation's handler (whose transaction may hold the parent's turn), and an installation that has the calls (0.12.0).
/// </summary>
internal static class ParentAdministration
{
    /// <param name="module">A module's own functions the call needs beside core's, and its refusal, by the schema, where they aren't granted.</param>
    public static async Task<OperationContext> OpenAsync(DbContext db, OperationContext context, string service, string what, string parent, bool write,
        CancellationToken ct, (IReadOnlyList<string> Functions, Func<string, string> Refused)? module = null)
    {
        if (!context.Scope.Platform || (write && !context.DeclaresWrite))
        {
            throw new InvalidOperationException(MembershipChecks.ParentNamedOutsidePlatform.Format(context.Descriptor.Name, service, what, parent,
                write ? " that writes" : "",
                write ? "name the parent from a platform write, [Operation(..., Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]; "
                        + "a member changes their own organization's at its level, without naming it (Level = ScopeLevel.Parent)"
                    : "name the parent from a platform operation, [Operation(..., Platform = true)]; a member lists their own organization's at its level (Level = ScopeLevel.Parent)"));
        }
        if (write && context.SentBy is { } sender)
        {
            throw new InvalidOperationException(MembershipChecks.ParentNamedSent.Format(context.Descriptor.Name, service, what, parent, sender.Descriptor.Name));
        }
        // Asked on every call, never kept: a Tool of an earlier release rerunning its grants takes them back from a running Host.
        var schema = db.LeveeSchemaName();
        var installed = await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
            $"select bool_and(coalesce(has_function_privilege(to_regprocedure(f), 'execute'), false)) as \"Value\" from unnest({{0}}::text[]) f",
            (object)LeveeSchema.ParentAdminFunctions(schema).Concat(module?.Functions ?? []).ToArray())).SingleAsync(ct);
        return installed ? context : throw new InvalidOperationException(module?.Refused(schema)
            ?? PostgresChecks.ParentAdminNotInstalled.Format(context.Descriptor.Name, service, what, parent, schema));
    }

    /// <summary>A membership holding <paramref name="roles"/> reaches what the caller's credential doesn't: refused as an invitation is.</summary>
    public static Error? Beyond(OperationContext context, OperationCatalog catalog, LeveeOptions options, IEnumerable<ResolvedRole> roles) =>
        CredentialLimits.Assigning(context, catalog, options, roles, "a parent's membership reaches every partition under it", "make a member");
}

/// <summary>Whether the installation holds a parent's members (0.10.0): one from before answers a partition's alone.</summary>
internal static class ParentMembership
{
    public static Task<bool> InstalledAsync(DbContext db, string schema, CancellationToken ct) =>
        db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
            $"select coalesce(has_function_privilege(to_regprocedure('{schema}.levee_parent_membership_mine()'), 'execute'), false) as \"Value\"")).SingleAsync(ct);
}

/// <summary>A person's own partitions, in their unscoped unit, through Levee's function: for Levee.Identity's consent page.</summary>
internal sealed class PostgresMemberPartitions<TContext>(TContext db, LeveeOptions options, ComposedModules? composed = null) : IMemberPartitions
    where TContext : DbContext
{
    public async Task<IReadOnlyList<Membership>> MineAsync(CancellationToken ct) =>
        [.. (await db.Database.SqlQuery<Row>(FormattableStringFactory.Create(
            $"select partition as \"Partition\", declared_roles as \"Roles\", tenant_roles as \"Tenant\" from {db.LeveeSchemaName()}.levee_membership_mine()")).ToListAsync(ct))
            .Select(r => new Membership(r.Partition, options.Roles.Set(r.Roles, r.Tenant)))];

    public async Task<MemberStanding> StandingAsync(IReadOnlyList<string> addresses, CancellationToken ct)
    {
        var schema = db.LeveeSchemaName();
        var parents = await ParentMembership.InstalledAsync(db, schema, ct);
        var invitations = composed?.Provides<IInvitations>() == true;
        // One statement, so one snapshot (each function is stable): an acceptance committing between two reads would leave
        // neither its invitation nor the membership it became. Without invitations composed, the memberships alone.
        var sql = $$"""
            select false as "Parent", null::uuid as "Id", partition as "Partition", declared_roles as "Roles", tenant_roles as "Tenant", null::timestamptz as "ExpiresAt" from {{schema}}.levee_membership_mine()
            """ + (parents ? $$"""

            union all select true, null, parent, declared_roles, tenant_roles, null from {{schema}}.levee_parent_membership_mine()
            """ : "") + (invitations ? $$"""

            union all select s.parent, s.id, s.scope, s.declared_roles, s.tenant_roles, s.expires_at from {{schema}}.levee_invitation_standing({0}) s
            """ : "");
        var rows = await db.Database.SqlQuery<Standing>(invitations ? FormattableStringFactory.Create(sql, (object)addresses.ToArray()) : FormattableStringFactory.Create(sql)).ToListAsync(ct);
        return new(
            [.. rows.Where(r => r.Id is null).Select(r => new Membership(r.Partition, options.Roles.Set(r.Roles, r.Tenant)) { Level = r.Parent ? ScopeLevel.Parent : ScopeLevel.Partition })],
            [.. rows.Where(r => r.Id is not null).Select(r => new PendingInvitation(r.Id!.Value, r.Partition, options.Roles.Set(r.Roles, r.Tenant), r.ExpiresAt!.Value) { Level = r.Parent ? ScopeLevel.Parent : ScopeLevel.Partition })]);
    }

    public async Task<MemberReach?> ReachAsync(IReadOnlyCollection<string> named, ReachCursor? after, int limit, CancellationToken ct)
    {
        var schema = db.LeveeSchemaName();
        // Asked each time, never kept: a schema upgraded, or its grants run, under a running Host is read from the next call.
        if (!await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
                $"select coalesce(has_function_privilege(to_regprocedure('{LeveeSchema.MembershipReach(schema)}'), 'execute'), false) as \"Value\"")).SingleAsync(ct))
        {
            return null;
        }
        // One statement, so what's asked after, their own and the page are one snapshot; one row past the page says there's
        // more. Each in the function's order, kept through the union.
        var sql = $$"""
            select 0 as "Part", r.n as "N", r.partition as "Partition", r.parent as "Parent", r.direct as "Direct"
              from {{schema}}.levee_membership_reach({0}::text[], null, null, null, {1}) with ordinality r(partition, parent, direct, n)
            """ + (limit > 0 ? $$"""

            union all
            select 1, r.n, r.partition, r.parent, r.direct
              from {{schema}}.levee_membership_reach(null, true, null, null, null) with ordinality r(partition, parent, direct, n)
            union all
            select 2, r.n, r.partition, r.parent, r.direct
              from {{schema}}.levee_membership_reach(null, false, {2}::text, {3}::text, {4}) with ordinality r(partition, parent, direct, n)
            """ : "") + """

            order by "Part", "N"
            """;
        object[] arguments = limit > 0
            ? [named.ToArray(), named.Count, (object?)after?.Parent ?? DBNull.Value, (object?)after?.Partition ?? DBNull.Value, limit + 1]
            : [named.ToArray(), named.Count];
        var rows = await db.Database.SqlQuery<ReachRow>(FormattableStringFactory.Create(sql, arguments)).ToListAsync(ct);
        List<Reached> Part(int part) => [.. rows.Where(r => r.Part == part).Select(r => new Reached(r.Partition, r.Parent, r.Direct))];
        var page = Part(2);
        return new(Part(0), Part(1), [.. page.Take(limit)], page.Count > limit ? new ReachCursor(page[limit - 1].Parent!, page[limit - 1].Partition) : null);
    }

    private sealed class Row
    {
        public string Partition { get; init; } = "";
        public string[] Roles { get; init; } = [];
        public Guid[] Tenant { get; init; } = [];
    }

    private sealed class ReachRow
    {
        public int Part { get; init; }
        public long N { get; init; }
        public string Partition { get; init; } = "";
        public string? Parent { get; init; }
        public bool Direct { get; init; }
    }

    private sealed class Standing
    {
        public bool Parent { get; init; }
        public Guid? Id { get; init; }
        public string Partition { get; init; } = "";
        public string[] Roles { get; init; } = [];
        public Guid[] Tenant { get; init; } = [];
        public DateTimeOffset? ExpiresAt { get; init; }
    }
}
