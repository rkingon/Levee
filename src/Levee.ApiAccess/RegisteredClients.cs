using System.Runtime.CompilerServices;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Levee.ApiAccess;

/// <summary>
/// Registered clients through Levee's functions, in the operation's own transaction: a scope's write, or a member's at a parent's
/// level, issues, hands over and revokes its own clients, so a write rolled back leaves no client anywhere; its read lists them;
/// the runtime role reaches the table not at all. A client holds no holder, so a held call manages none, as it manages no key of the scope's own.
/// </summary>
internal sealed class PostgresRegisteredClients(DbContext db, CurrentOperation current, LeveeOptions options, OperationCatalog catalog) : IRegisteredClients
{
    private string Schema => db.LeveeSchemaName();

    public Task<Result<IssuedClient>> IssueAsync(Guid id, IReadOnlyCollection<string> access, CancellationToken ct) => IssueAsync(id, access, handedOver: true, ct);

    public Task<Result<IssuedClient>> IssueForHandOverAsync(Guid id, IReadOnlyCollection<string> access, CancellationToken ct) =>
        IssueAsync(id, access, handedOver: false, ct);

    public async Task<bool> HandOverAsync(Guid id, CancellationToken ct)
    {
        if (InScope("hand over a client", write: true).Scope.Holder is not null)
        {
            return false;
        }
        return await db.Database.SqlQuery<bool>(FormattableStringFactory.Create($"select {Schema}.levee_registered_client_hand_over({{0}}) as \"Value\"", id))
            .SingleAsync(ct);
    }

    private async Task<Result<IssuedClient>> IssueAsync(Guid id, IReadOnlyCollection<string> access, bool handedOver, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        var context = InScope("register a client", write: true);
        // A client's token names no holder, so one registered by a held call would drop the holder its caller is kept to.
        if (context.Scope.Holder is { } holder)
        {
            return Error.Forbidden(LeveeErrors.HolderElsewhere, $"{context.Descriptor.Name} holds {holder}, and a registered client holds none.");
        }
        var issuable = CredentialLimits.Issuable(access, context, catalog, options, "A client");
        if (!issuable.IsSuccess)
        {
            return issuable.Error;
        }
        var words = issuable.Value;
        var lead = options.Leads.RegisteredClients?.Current
            ?? throw new InvalidOperationException(CredentialLeadChecks.Undeclared.Format("IRegisteredClients", CredentialLeads.RegisteredClient, nameof(CredentialLeads.RegisteredClients)));
        var (clientId, secret, hash) = ClientText.Make(lead);
        await db.Database.SqlQuery<int>(FormattableStringFactory.Create(
            $"select 1 as \"Value\" from {Schema}.levee_registered_client_issue({{0}}, {{1}}, {{2}}, {{3}}, {{4}})", id, clientId, hash, words, handedOver)).SingleAsync(ct);
        return new IssuedClient(id, clientId, secret);
    }

    public async Task<bool> RevokeAsync(Guid id, CancellationToken ct)
    {
        if (InScope("revoke a client", write: true).Scope.Holder is not null)
        {
            return false;
        }
        return await db.Database.SqlQuery<bool>(FormattableStringFactory.Create($"select {Schema}.levee_registered_client_revoke({{0}}) as \"Value\"", id))
            .SingleAsync(ct);
    }

    public async Task<IReadOnlyList<RegisteredClient>> ListAsync(CancellationToken ct)
    {
        var context = InScope("list clients", write: false);
        // A client's activation is written outside any operation, so no generation covers it, and nothing keeps what this answers.
        if (context.Descriptor.Cached is not null)
        {
            throw new InvalidOperationException(RegisteredClientChecks.ListCached.Format(context.Descriptor.Name));
        }
        context.ReadsBeyondEveryPartition();
        if (context.Scope.Holder is not null)
        {
            return [];
        }
        var rows = await db.Database.SqlQuery<ClientRow>(FormattableStringFactory.Create(
            $"select id as \"Id\", client_id as \"ClientId\", access as \"Access\", issued_by as \"IssuedBy\", issued_at as \"IssuedAt\", "
            + $"activated_at as \"ActivatedAt\", revoked_at as \"RevokedAt\", handed_over_at as \"HandedOverAt\" from {Schema}.levee_registered_client_listed()")).ToListAsync(ct);
        return [.. rows.Select(r => new RegisteredClient(r.Id, r.ClientId, r.Access, r.IssuedBy, r.IssuedAt, r.ActivatedAt, r.RevokedAt) { HandedOverAt = r.HandedOverAt })];
    }

    public async Task<Result<IssuedClient>> IssueAsync(CredentialTarget target, Guid id, IReadOnlyCollection<string> access, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(access);
        var context = NamedCredential.Open(current, nameof(IRegisteredClients), "register a client", target, write: true);
        if (NamedCredential.Unfit(ReceiptKind.RegisteredClient, target, null, context.Now) is { } unfit)
        {
            return unfit;
        }
        var issuable = NamedCredential.Issuable(access, context, catalog, options, "A client");
        if (!issuable.IsSuccess)
        {
            return issuable.Error;
        }
        var lead = options.Leads.RegisteredClients?.Current
            ?? throw new InvalidOperationException(CredentialLeadChecks.Undeclared.Format("IRegisteredClients", CredentialLeads.RegisteredClient, nameof(CredentialLeads.RegisteredClients)));
        var (clientId, secret, hash) = ClientText.Make(lead);
        await db.Database.SqlQuery<int>(FormattableStringFactory.Create(
            $"select 1 as \"Value\" from {Schema}.levee_registered_client_admin_issue({{0}}, {{1}}, {{2}}, {{3}}, {{4}}, {{5}})",
            target.ScopeKey, target.Parent, id, clientId, hash, issuable.Value)).SingleAsync(ct);
        return new IssuedClient(id, clientId, secret);
    }

    public async Task<bool> RevokeAsync(CredentialTarget target, Guid id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        NamedCredential.Open(current, nameof(IRegisteredClients), "revoke a client", target, write: true);
        return target.Holder is null && await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
            $"select {Schema}.levee_registered_client_admin_revoke({{0}}, {{1}}, {{2}}) as \"Value\"", target.ScopeKey, target.Parent, id)).SingleAsync(ct);
    }

    public async Task<IReadOnlyList<RegisteredClient>> ListAsync(CredentialTarget target, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        NamedCredential.Listing(NamedCredential.Open(current, nameof(IRegisteredClients), "list clients", target, write: false), RegisteredClientChecks.ListCached);
        if (target.Holder is not null)
        {
            return [];
        }
        var rows = await db.Database.SqlQuery<ClientRow>(FormattableStringFactory.Create(
            $"select id as \"Id\", client_id as \"ClientId\", access as \"Access\", issued_by as \"IssuedBy\", issued_at as \"IssuedAt\", "
            + $"activated_at as \"ActivatedAt\", revoked_at as \"RevokedAt\", handed_over_at as \"HandedOverAt\" from {Schema}.levee_registered_client_admin_list({{0}}, {{1}})",
            target.ScopeKey, target.Parent)).ToListAsync(ct);
        return [.. rows.Select(r => new RegisteredClient(r.Id, r.ClientId, r.Access, r.IssuedBy, r.IssuedAt, r.ActivatedAt, r.RevokedAt) { HandedOverAt = r.HandedOverAt })];
    }

    public async Task<Result<bool>> ChangeAccessAsync(Guid id, IReadOnlyCollection<string> add, IReadOnlyCollection<string> remove, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(add);
        ArgumentNullException.ThrowIfNull(remove);
        var context = InScope("change a client's access", write: true);
        if (context.Scope.Holder is not null)
        {
            return false;
        }
        var change = AccessChange.Of(add, remove, words => CredentialLimits.Issuable(words, context, catalog, options, "A client"));
        return !change.IsSuccess ? change.Error : AccessChange.Answer(await db.Database.SqlQuery<string?>(FormattableStringFactory.Create(
            $"select {Schema}.levee_registered_client_change({{0}}, {{1}}, {{2}}) as \"Value\"", id, change.Value.Add, change.Value.Remove)).SingleAsync(ct));
    }

    public async Task<Result<bool>> ChangeAccessAsync(CredentialTarget target, Guid id, IReadOnlyCollection<string> add, IReadOnlyCollection<string> remove, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(add);
        ArgumentNullException.ThrowIfNull(remove);
        var context = NamedCredential.Open(current, nameof(IRegisteredClients), "change a client's access", target, write: true);
        // A caller bound to one scope key names no credential anywhere, a narrowing included.
        if (CredentialLimits.BoundTo(context.Principal).Any())
        {
            return Error.Forbidden(LeveeErrors.AccessBeyondIssuer, "The caller's credential is bound to one scope key, and names no credential anywhere.");
        }
        if (target.Holder is not null)
        {
            return false;
        }
        var change = AccessChange.Of(add, remove, words => NamedCredential.Issuable(words, context, catalog, options, "A client"));
        return !change.IsSuccess ? change.Error : AccessChange.Answer(await db.Database.SqlQuery<string?>(FormattableStringFactory.Create(
            $"select {Schema}.levee_registered_client_admin_change({{0}}, {{1}}, {{2}}, {{3}}, {{4}}) as \"Value\"",
            target.ScopeKey, target.Parent, id, change.Value.Add, change.Value.Remove)).SingleAsync(ct));
    }

    private OperationContext InScope(string what, bool write)
    {
        var context = AmbientOperation.Current is OperationContext running && ReferenceEquals(running, current.Context)
            ? running
            : throw new InvalidOperationException(RegisteredClientChecks.OutsideHandler.Format(what));
        if ((context.Scope.Key is null && !MemberAtParent(context)) || (write && !context.DeclaresWrite))
        {
            throw new InvalidOperationException(RegisteredClientChecks.OutsideScope.Format(context.Descriptor.Name, what,
                context.Scope.Key is null && !MemberAtParent(context) ? "in no scope" : "without declaring a write",
                write ? "register, hand over, change and revoke clients in a scope's write (IScopedOperation or CallerScoped, Effects.Write), or an organization's in its member's write at its level (Level = ScopeLevel.Parent, IParentScopedOperation)"
                    : "list clients from an operation in the scope, or at the organization's level by its member"));
        }
        return context;
    }

    // A parent's client is its members' to register: a caller held to the parent by its credentials reads there, and changes nothing.
    private static bool MemberAtParent(OperationContext context) => context.Scope.Parent is not null && context.Principal is IMemberPrincipal and not IParentScopedPrincipal;

    private sealed class ClientRow
    {
        public Guid Id { get; init; }
        public string ClientId { get; init; } = "";
        public string[] Access { get; init; } = [];
        public string IssuedBy { get; init; } = "";
        public DateTimeOffset IssuedAt { get; init; }
        public DateTimeOffset? ActivatedAt { get; init; }
        public DateTimeOffset? RevokedAt { get; init; }
        public DateTimeOffset? HandedOverAt { get; init; }
    }
}

/// <summary>
/// A client's access changed: words to add, held to the caller as any client's words are, and words to remove, held to nothing but
/// being words, so a caller narrows a client holding words it lacks, or words no operation declares any more.
/// </summary>
internal static class AccessChange
{
    public static Result<(string[] Add, string[] Remove)> Of(IReadOnlyCollection<string> add, IReadOnlyCollection<string> remove, Func<IReadOnlyCollection<string>, Result<string[]>> issuable)
    {
        // A wire's array can carry a null its type says it can't.
        if (add.Concat(remove).Any(string.IsNullOrWhiteSpace))
        {
            return Error.Validation(LeveeErrors.AccessUnknown, "An access word is blank.");
        }
        var removed = remove.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (add.Count == 0 && removed.Length == 0)
        {
            return Error.Validation(LeveeErrors.InvalidInput, "A client's access is changed by a word to add or to remove.");
        }
        if (add.Intersect(removed, StringComparer.Ordinal).FirstOrDefault() is { } both)
        {
            return Error.Validation(LeveeErrors.InvalidInput, $"'{both}' is named to add and to remove.");
        }
        if (add.Count == 0)
        {
            return (Array.Empty<string>(), removed);
        }
        var added = issuable(add);
        return added.IsSuccess ? (added.Value, removed) : added.Error;
    }

    public static Result<bool> Answer(string? changed) => changed switch
    {
        null => false,
        "empty" => Error.Validation(LeveeErrors.InvalidInput, "The change would leave the client no access word: revoke it instead."),
        _ => true,
    };
}

/// <summary>Levee's clients unit's reads of a registered client, and its activation.</summary>
internal sealed class PostgresRegisteredClientStore(DbContext db) : IRegisteredClientStore
{
    private string Schema => db.LeveeSchemaName();

    public Task<StoredClient?> ResolveAsync(string clientId, CancellationToken ct) =>
        RowAsync(FormattableStringFactory.Create($"{Columns} from {Schema}.levee_registered_client_found({{0}})", clientId), ct);

    public Task<StoredClient?> ActivateAsync(string clientId, IReadOnlyCollection<string> access, int generation, CancellationToken ct) =>
        RowAsync(FormattableStringFactory.Create($"{Columns} from {Schema}.levee_registered_client_take({{0}}, {{1}}, {{2}})", clientId, access.ToArray(), generation), ct);

    public Task<bool> LiveAsync(Guid id, int generation, CancellationToken ct) =>
        db.Database.SqlQuery<bool>(FormattableStringFactory.Create($"select {Schema}.levee_registered_client_live({{0}}, {{1}}) as \"Value\"", id, generation)).SingleAsync(ct);

    private const string Columns = "select id as \"Id\", hash as \"Hash\", scope_key as \"ScopeKey\", parent as \"Parent\", access as \"Access\", "
        + "handed_over as \"HandedOver\", revoked as \"Revoked\", adopted as \"Adopted\", generation as \"Generation\"";

    private async Task<StoredClient?> RowAsync(FormattableString query, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<StoredRow>(query).ToListAsync(ct);
        return rows is [var row]
            ? new StoredClient(row.Id, row.Hash, ClientBinding.Of(row.ScopeKey, row.Parent), row.Access, row.HandedOver, row.Revoked, row.Adopted, row.Generation)
            : null;
    }

    private sealed class StoredRow
    {
        public Guid Id { get; init; }
        public byte[] Hash { get; init; } = [];
        public string? ScopeKey { get; init; }
        public string? Parent { get; init; }
        public string[] Access { get; init; } = [];
        public bool HandedOver { get; init; }
        public bool Revoked { get; init; }
        public bool Adopted { get; init; }
        public int Generation { get; init; }
    }
}

internal static class RegisteredClientChecks
{
    private const string Area = "Security";

    public static readonly RunTimeCheck OutsideHandler = new(Area,
        "IRegisteredClients was asked to {0} outside an operation's handler (an access policy, an admission, a task left running), where no unit of work holds it to a write. "
        + "Fix: register, revoke and list clients in the handler of the scope's operation, awaited before it returns.");

    public static readonly RunTimeCheck OutsideScope = new(Area,
        "{0} asked IRegisteredClients to {1} {2}: a client is a scope's. Fix: {3}.");

    public static readonly RunTimeCheck ListCached = new(Area,
        "{0} listed registered clients from a [Cached] read, and a client's activation is recorded outside any write's generation, so a kept answer would go stale. "
        + "Fix: take [Cached] off the read.");
}
