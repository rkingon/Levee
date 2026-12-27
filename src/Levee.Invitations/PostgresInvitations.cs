using System.Runtime.CompilerServices;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Invitations;

/// <summary>
/// Invitations through the module's functions, in the operation's own transaction: a partition's write invites and revokes, a
/// partition's operation lists them, a person reads and declines their own by their verified addresses, and the runtime role
/// reaches the table not at all.
/// </summary>
internal sealed class PostgresInvitations(DbContext db, CurrentOperation current, LeveeOptions options, InvitationOptions invitations, OperationCatalog catalog,
    IServiceProvider services) : IInvitations
{
    private string Schema => db.LeveeSchemaName();

    // A named parent's invitations need the module's own calls granted too, asked on every call as core's are.
    private (IReadOnlyList<string>, Func<string, string>) Named(string what, string parent) => (InvitationsSchema.NamedParent(Schema),
        schema => InvitationChecks.NamedParentNotInstalled.Format(Running(what).Descriptor.Name, nameof(IInvitations), what, parent, schema));

    public Task<Result<Invitation>> InviteAsync(string address, IReadOnlyCollection<MembershipRole> roles, DateTimeOffset expiresAt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(address);
        var requested = options.Roles.Requested(roles, nameof(roles));
        return InviteAsync(InPartition("invite", write: true), named: null, address, requested, expiresAt, ct);
    }

    public async Task<Result<Invitation>> InviteAsync(string parent, string address, IReadOnlyCollection<MembershipRole> roles, DateTimeOffset expiresAt, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parent);
        ArgumentNullException.ThrowIfNull(address);
        var requested = options.Roles.Requested(roles, nameof(roles));
        var context = await ParentAdministration.OpenAsync(db, Running("invite"), nameof(IInvitations), "invite to", parent, write: true, ct, Named("invite to", parent));
        return await InviteAsync(context, parent, address, requested, expiresAt, ct);
    }

    public async Task<bool> RevokeAsync(string parent, Guid id, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parent);
        var context = await ParentAdministration.OpenAsync(db, Running("revoke an invitation"), nameof(IInvitations), "revoke an invitation to", parent, write: true, ct, Named("revoke an invitation to", parent));
        context.HoldsParentTurn = true;
        return await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
            $"select {Schema}.levee_parent_invitation_admin_revoke({{0}}, {{1}}) as \"Value\"", parent, id)).SingleAsync(ct);
    }

    public async Task<IReadOnlyList<Invitation>> ListAsync(string parent, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parent);
        var context = await ParentAdministration.OpenAsync(db, Running("list invitations"), nameof(IInvitations), "list the invitations to", parent, write: false, ct, Named("list the invitations to", parent));
        // An invitation expires with no write, so no generation covers what this answers, however many reads up.
        context.ReadsBeyondEveryPartition();
        return Listed(await db.Database.SqlQuery<ListedRow>(FormattableStringFactory.Create(
            $"select {ListedColumns} from {Schema}.levee_parent_invitation_admin_list({{0}})", parent)).ToListAsync(ct));
    }

    /// <summary>
    /// An invitation to the operation's partition, to its parent at its level, or to <paramref name="named"/>, the parent a
    /// platform write names: refused alike, and delivered before its row is written.
    /// </summary>
    private async Task<Result<Invitation>> InviteAsync(OperationContext context, string? named, string address, RoleSet roles, DateTimeOffset expiresAt,
        CancellationToken ct)
    {
        if (options.Roles.Undeclared(roles) is { } undeclared)
        {
            throw new InvalidOperationException(InvitationChecks.InvitedRoleUndeclared.Format(context.Descriptor.Name, undeclared, string.Join(", ", options.Roles.Names)));
        }
        if (expiresAt <= context.Now)
        {
            throw new InvalidOperationException(InvitationChecks.InvitedUntilPast.Format(context.Descriptor.Name, expiresAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture)));
        }
        if (Addresses.Canonical(address) is not { } canonical)
        {
            return Error.Validation(LeveeErrors.InvalidInput, "The address is neither an email address nor a phone number (+ and 8 to 15 digits).");
        }
        // Resolving a named parent's role takes the parent's turn, held whatever it answers.
        context.HoldsParentTurn |= named is not null && roles.TenantIds.Length > 0;
        var resolved = await TenantRoleResolution.ResolveAsync(db, options, roles, named, ct);
        if (!resolved.IsSuccess)
        {
            return resolved.Error;
        }
        // A membership reaches every mode of its partition, which a credential bound to one scope key, even the bare partition's, doesn't.
        if (CredentialLimits.Assigning(context, catalog, options, resolved.Value, "a membership reaches every mode of the partition", "invite as") is { } refused)
        {
            return refused;
        }
        var parent = context.Scope.Parent;
        Guid? pending;
        if (named is not null)
        {
            context.HoldsParentTurn = true;
            var slot = await db.Database.SqlQuery<SlotRow>(FormattableStringFactory.Create(
                $"select o_parent as \"Parent\", o_id as \"Id\" from {Schema}.levee_parent_invitation_admin_slot({{0}}, {{1}})", named, canonical)).SingleAsync(ct);
            (parent, pending) = (slot.Parent, slot.Id);
        }
        else
        {
            pending = await db.Database.SqlQuery<Guid?>(FormattableStringFactory.Create(
                $"select {Schema}.{(parent is null ? "levee_invitation_slot" : "levee_parent_invitation_slot")}({{0}}) as \"Value\"", canonical)).SingleAsync(ct);
        }
        var id = pending ?? context.NewId();
        var trimmed = address.Trim();
        // Before the row: a delivery the queue refuses leaves no invitation it would have announced. A parent's is delivered
        // only through the delivery declared for parents, never as a partition's.
        if (parent is not null && invitations is { Delivery: { } partitions, ParentDelivery: null })
        {
            throw new InvalidOperationException(InvitationChecks.ParentUndelivered.Format(context.Descriptor.Name, partitions.Operation.Name));
        }
        if ((parent is null ? invitations.Delivery : invitations.ParentDelivery) is { } delivery)
        {
            var jobs = services.GetService<IPlatformJobs>() ?? throw new InvalidOperationException(InvitationChecks.DeliveryWithoutJobs.Format(context.Descriptor.Name, delivery.Operation.Name, parent is null ? nameof(InvitationOptions.Deliver) : nameof(InvitationOptions.DeliverToParents)));
            // As the platform: the inviter's membership, or their account, may be gone by the time it's sent.
            var enqueued = await jobs.EnqueueAsAsync(InvitationSender.Principal,
                delivery.Make(new InvitationDelivery(id, trimmed, parent ?? context.Scope.Partition!, roles, expiresAt, context.Principal.Subject)
                {
                    Level = parent is null ? ScopeLevel.Partition : ScopeLevel.Parent,
                    RoleNames = [.. roles.Select(r => resolved.Value.First(v => v.Role.Equals(r)).Name)],
                }), null, ct);
            if (!enqueued.IsSuccess)
            {
                return enqueued.Error;
            }
        }
        var row = await (named is not null
            ? db.Database.SqlQuery<InvitedRow>(FormattableStringFactory.Create(
                $"select o_id as \"Id\", o_invited_at as \"InvitedAt\" from {Schema}.levee_parent_invitation_admin_invite({{0}}, {{1}}, {{2}}, {{3}}, {{4}}, {{5}}, {{6}})",
                named, id, trimmed, canonical, roles.DeclaredNames, roles.TenantIds, expiresAt.ToUniversalTime()))
            : db.Database.SqlQuery<InvitedRow>(FormattableStringFactory.Create(
                $"select o_id as \"Id\", o_invited_at as \"InvitedAt\" from {Schema}.{(parent is null ? "levee_invitation_invite" : "levee_parent_invitation_invite")}({{0}}, {{1}}, {{2}}, {{3}}, {{4}}, {{5}})",
                id, trimmed, canonical, roles.DeclaredNames, roles.TenantIds, expiresAt.ToUniversalTime()))).SingleAsync(ct);
        return new Invitation(row.Id, trimmed, roles, context.Principal.Subject, row.InvitedAt, expiresAt, InvitationState.Pending, null);
    }

    public async Task<bool> RevokeAsync(Guid id, CancellationToken ct)
    {
        var context = InPartition("revoke an invitation", write: true);
        return await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
            $"select {Schema}.{(context.Scope.Parent is null ? "levee_invitation_revoke" : "levee_parent_invitation_revoke")}({{0}}) as \"Value\"", id)).SingleAsync(ct);
    }

    public async Task<IReadOnlyList<Invitation>> ListAsync(CancellationToken ct)
    {
        var context = InPartition("list invitations", write: false);
        // An invitation expires with no write, so no generation covers what this answers.
        if (context.Descriptor.Cached is not null)
        {
            throw new InvalidOperationException(InvitationChecks.InvitationsCached.Format(context.Descriptor.Name, "the partition's invitations"));
        }
        context.ReadsBeyondEveryPartition();
        return Listed(await db.Database.SqlQuery<ListedRow>(FormattableStringFactory.Create(
            $"select {ListedColumns} from {Schema}.{(context.Scope.Parent is null ? "levee_invitation_list" : "levee_parent_invitation_list")}()")).ToListAsync(ct));
    }

    private const string ListedColumns = "id as \"Id\", address as \"Address\", declared_roles as \"Roles\", tenant_roles as \"Tenant\", invited_by as \"InvitedBy\", invited_at as \"InvitedAt\", "
        + "expires_at as \"ExpiresAt\", state as \"State\", ended_at as \"EndedAt\"";

    private List<Invitation> Listed(List<ListedRow> rows) =>
        [.. rows.Select(r => new Invitation(r.Id, r.Address, options.Roles.Set(r.Roles, r.Tenant), r.InvitedBy, r.InvitedAt, r.ExpiresAt, StateOf(r.State), r.EndedAt))];

    public async Task<IReadOnlyList<PendingInvitation>> MineAsync(CancellationToken ct)
    {
        var context = Own("list its own invitations", write: false);
        if (context.Descriptor.Cached is not null)
        {
            throw new InvalidOperationException(InvitationChecks.InvitationsCached.Format(context.Descriptor.Name, "its caller's own invitations"));
        }
        context.ReadsBeyondEveryPartition();
        var addresses = await VerifiedAddresses.OfAsync(services, context.Principal, context.Descriptor.Name, ct);
        var rows = await db.Database.SqlQuery<PendingRow>(FormattableStringFactory.Create(
            $"select id as \"Id\", partition as \"Partition\", declared_roles as \"Roles\", tenant_roles as \"Tenant\", expires_at as \"ExpiresAt\" from {Schema}.levee_invitation_mine({{0}})",
            (object)addresses)).ToListAsync(ct);
        var parents = await ParentMembership.InstalledAsync(db, Schema, ct)
            ? await db.Database.SqlQuery<PendingRow>(FormattableStringFactory.Create(
                $"select id as \"Id\", parent as \"Partition\", declared_roles as \"Roles\", tenant_roles as \"Tenant\", expires_at as \"ExpiresAt\" from {Schema}.levee_parent_invitation_mine({{0}})",
                (object)addresses)).ToListAsync(ct)
            : [];
        return [.. rows.Select(r => new PendingInvitation(r.Id, r.Partition, options.Roles.Set(r.Roles, r.Tenant), r.ExpiresAt)),
            .. parents.Select(r => new PendingInvitation(r.Id, r.Partition, options.Roles.Set(r.Roles, r.Tenant), r.ExpiresAt) { Level = ScopeLevel.Parent })];
    }

    public async Task<bool> DeclineAsync(Guid id, CancellationToken ct)
    {
        var context = Own("decline an invitation", write: true);
        var addresses = await VerifiedAddresses.OfAsync(services, context.Principal, context.Descriptor.Name, ct);
        // An id is one invitation's, a partition's or a parent's.
        return await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
            $"select {Schema}.levee_invitation_decline({{0}}, {{1}}) as \"Value\"", id, addresses)).SingleAsync(ct)
            || (await ParentMembership.InstalledAsync(db, Schema, ct) && await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
                $"select {Schema}.levee_parent_invitation_decline({{0}}, {{1}}) as \"Value\"", id, addresses)).SingleAsync(ct));
    }

    private static InvitationState StateOf(string state) => state switch
    {
        "pending" => InvitationState.Pending,
        "accepted" => InvitationState.Accepted,
        "declined" => InvitationState.Declined,
        "revoked" => InvitationState.Revoked,
        _ => InvitationState.Expired,
    };

    private OperationContext InPartition(string what, bool write)
    {
        var context = Running(what);
        if ((context.Scope.Key is null && context.Scope.Parent is null) || (write && !context.DeclaresWrite))
        {
            throw new InvalidOperationException(InvitationChecks.InvitationOutsidePartition.Format(context.Descriptor.Name, what,
                context.Scope.Key is null && context.Scope.Parent is null ? "in no partition" : "without declaring a write",
                write ? "invite and revoke in a partition's write (IScopedOperation, Effects.Write), or an organization's in a member's write at its level (Level = ScopeLevel.Parent, IParentScopedOperation)"
                    : "list invitations from an operation in the partition (IScopedOperation), or an organization's from a member's operation at its level"));
        }
        if (write && context.Descriptor.Joins == Join.Invited)
        {
            throw new InvalidOperationException(InvitationChecks.InvitationByJoin.Format(context.Descriptor.Name, what));
        }
        return context;
    }

    private OperationContext Own(string what, bool write)
    {
        var context = Running(what);
        if (context.Principal is not IMemberPrincipal || !context.Scope.Unscoped || (write && !context.DeclaresWrite))
        {
            throw new InvalidOperationException(InvitationChecks.InvitationNotThePersons.Format(context.Descriptor.Name, what, context.Principal.GetType().Name,
                context.Scope.Unscoped ? "" : " in a scope", write ? ", Effects = Effects.Write, Idempotency = Idempotency.Idempotent" : ""));
        }
        return context;
    }

    private OperationContext Running(string what) =>
        AmbientOperation.Current is OperationContext running && ReferenceEquals(running, current.Context)
            ? running
            : throw new InvalidOperationException(InvitationChecks.InvitationOutsideHandler.Format(what));

    private sealed class SlotRow
    {
        public string Parent { get; init; } = "";
        public Guid? Id { get; init; }
    }

    private sealed class InvitedRow
    {
        public Guid Id { get; init; }
        public DateTimeOffset InvitedAt { get; init; }
    }

    private sealed class ListedRow
    {
        public Guid Id { get; init; }
        public string Address { get; init; } = "";
        public string[] Roles { get; init; } = [];
        public Guid[] Tenant { get; init; } = [];
        public string InvitedBy { get; init; } = "";
        public DateTimeOffset InvitedAt { get; init; }
        public DateTimeOffset ExpiresAt { get; init; }
        public string State { get; init; } = "";
        public DateTimeOffset? EndedAt { get; init; }
    }

    private sealed class PendingRow
    {
        public Guid Id { get; init; }
        public string Partition { get; init; } = "";
        public string[] Roles { get; init; } = [];
        public Guid[] Tenant { get; init; } = [];
        public DateTimeOffset ExpiresAt { get; init; }
    }
}
