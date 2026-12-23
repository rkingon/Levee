using System.Runtime.CompilerServices;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Levee.ApiAccess;

/// <summary>
/// API keys through Levee's functions, in the operation's own transaction: a scope's write issues and revokes its own keys, a
/// scope's read lists them, each within the call's holder's reach, and the runtime role reaches the table not at all.
/// </summary>
internal sealed class PostgresApiKeys(DbContext db, CurrentOperation current, LeveeOptions options, OperationCatalog catalog) : IApiKeys
{
    private string Schema => db.LeveeSchemaName();

    public Task<Result<IssuedApiKey>> IssueAsync(Guid id, IReadOnlyCollection<string> access, DateTimeOffset? expiresAt, CancellationToken ct) =>
        IssueAsync(id, null, access, expiresAt, ct);

    public Task<Result<IssuedApiKey>> IssueForAsync(Guid id, string holder, IReadOnlyCollection<string> access, DateTimeOffset? expiresAt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(holder);
        return IssueAsync(id, holder, access, expiresAt, ct);
    }

    private async Task<Result<IssuedApiKey>> IssueAsync(Guid id, string? holder, IReadOnlyCollection<string> access, DateTimeOffset? expiresAt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        var context = InScope("issue an API key", write: true);
        if (holder is not null && string.IsNullOrWhiteSpace(holder))
        {
            return Error.Validation(LeveeErrors.InvalidInput, "A key is issued for a holder that isn't blank.");
        }
        // A person consenting for a holder acts for it and isn't it: a key it issued would be the holder's credential in its hands.
        if (context.Scope.Consenting)
        {
            return Error.Forbidden(LeveeErrors.HolderElsewhere, $"{context.Descriptor.Name} consents for {context.Scope.Holder} (Holders = Holders.Consent), and a key is "
                + "issued by its holder, or by an operation reaching every holder (Holders = Holders.Any).");
        }
        // A key is the holder it's issued for, so issuing one is that holder's own, or its manager's: a held call issuing a key for no
        // holder, or a sibling, would hand on what its caller is kept from.
        if (!context.Scope.EveryHolder && holder != context.Scope.Holder)
        {
            return Error.Forbidden(LeveeErrors.HolderElsewhere, holder is null
                ? $"{context.Descriptor.Name} holds {context.Scope.Holder}, so a key it issues is for {context.Scope.Holder} too."
                : $"{context.Descriptor.Name} issues a key for {holder}, and {(context.Scope.Holder is { } own ? $"holds {own}" : "holds none")}: a holder's key is issued by that holder, or by an operation reaching every holder (Holders = Holders.Any).");
        }
        var issuable = CredentialLimits.Issuable(access, context, catalog, options, "A key");
        if (!issuable.IsSuccess)
        {
            return issuable.Error;
        }
        var words = issuable.Value;
        var lead = options.Leads.ApiKeys?.Current
            ?? throw new InvalidOperationException(CredentialLeadChecks.Undeclared.Format("IApiKeys", CredentialLeads.ApiKey, nameof(CredentialLeads.ApiKeys)));
        var (prefix, key, hash) = ApiKeyText.Make(lead);
        await db.Database.SqlQuery<int>(FormattableStringFactory.Create(
            $"select 1 as \"Value\" from {Schema}.levee_api_key_issue({{0}}, {{1}}, {{2}}, {{3}}, {{4}}, {{5}}, {{6}})",
            id, lead, prefix, hash, words, expiresAt?.ToUniversalTime(), holder)).SingleAsync(ct);
        return new IssuedApiKey(id, prefix, key);
    }

    public async Task<bool> RevokeAsync(Guid id, CancellationToken ct)
    {
        InScope("revoke an API key", write: true);
        return await db.Database.SqlQuery<bool>(FormattableStringFactory.Create($"select {Schema}.levee_api_key_revoke({{0}}) as \"Value\"", id))
            .SingleAsync(ct);
    }

    public async Task<IReadOnlyList<ApiKey>> ListAsync(CancellationToken ct)
    {
        var context = InScope("list API keys", write: false);
        // A key's last use is written outside any operation, so no generation covers it, and nothing keeps what this answers.
        if (context.Descriptor.Cached is not null)
        {
            throw new InvalidOperationException(ApiKeyChecks.ListCached.Format(context.Descriptor.Name));
        }
        context.ReadsBeyondEveryPartition();
        var rows = await db.Database.SqlQuery<KeyRow>(FormattableStringFactory.Create(
            $"select id as \"Id\", prefix as \"Prefix\", access as \"Access\", issued_by as \"IssuedBy\", issued_at as \"IssuedAt\", "
            + $"expires_at as \"ExpiresAt\", revoked_at as \"RevokedAt\", last_used_at as \"LastUsedAt\", holder as \"Holder\" from {Schema}.levee_api_key_list()")).ToListAsync(ct);
        return [.. rows.Select(r => new ApiKey(r.Id, r.Prefix, r.Access, r.IssuedBy, r.IssuedAt, r.ExpiresAt, r.RevokedAt, r.LastUsedAt) { Holder = r.Holder })];
    }

    public async Task<Result<IssuedApiKey>> IssueAsync(CredentialTarget target, Guid id, IReadOnlyCollection<string> access, DateTimeOffset? expiresAt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(access);
        var context = NamedCredential.Open(current, nameof(IApiKeys), "issue an API key", target, write: true);
        if (NamedCredential.Unfit(ReceiptKind.ApiKey, target, expiresAt, context.Now) is { } unfit)
        {
            return unfit;
        }
        var issuable = NamedCredential.Issuable(access, context, catalog, options, "A key");
        if (!issuable.IsSuccess)
        {
            return issuable.Error;
        }
        var lead = options.Leads.ApiKeys?.Current
            ?? throw new InvalidOperationException(CredentialLeadChecks.Undeclared.Format("IApiKeys", CredentialLeads.ApiKey, nameof(CredentialLeads.ApiKeys)));
        var (prefix, key, hash) = ApiKeyText.Make(lead);
        await db.Database.SqlQuery<int>(FormattableStringFactory.Create(
            $"select 1 as \"Value\" from {Schema}.levee_api_key_admin_issue({{0}}, {{1}}, {{2}}, {{3}}, {{4}}, {{5}}, {{6}}, {{7}})",
            target.ScopeKey, target.Holder, id, lead, prefix, hash, issuable.Value, expiresAt?.ToUniversalTime())).SingleAsync(ct);
        return new IssuedApiKey(id, prefix, key);
    }

    public async Task<bool> RevokeAsync(CredentialTarget target, Guid id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        NamedCredential.Open(current, nameof(IApiKeys), "revoke an API key", target, write: true);
        return target.ScopeKey is not null && await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
            $"select {Schema}.levee_api_key_admin_revoke({{0}}, {{1}}, {{2}}) as \"Value\"", target.ScopeKey, target.Holder, id)).SingleAsync(ct);
    }

    public async Task<IReadOnlyList<ApiKey>> ListAsync(CredentialTarget target, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        NamedCredential.Listing(NamedCredential.Open(current, nameof(IApiKeys), "list API keys", target, write: false), ApiKeyChecks.ListCached);
        if (target.ScopeKey is null)
        {
            return [];
        }
        var rows = await db.Database.SqlQuery<KeyRow>(FormattableStringFactory.Create(
            $"select id as \"Id\", prefix as \"Prefix\", access as \"Access\", issued_by as \"IssuedBy\", issued_at as \"IssuedAt\", "
            + $"expires_at as \"ExpiresAt\", revoked_at as \"RevokedAt\", last_used_at as \"LastUsedAt\", holder as \"Holder\" from {Schema}.levee_api_key_admin_list({{0}}, {{1}})",
            target.ScopeKey, target.Holder)).ToListAsync(ct);
        return [.. rows.Select(r => new ApiKey(r.Id, r.Prefix, r.Access, r.IssuedBy, r.IssuedAt, r.ExpiresAt, r.RevokedAt, r.LastUsedAt) { Holder = r.Holder })];
    }

    private OperationContext InScope(string what, bool write)
    {
        var context = AmbientOperation.Current is OperationContext running && ReferenceEquals(running, current.Context)
            ? running
            : throw new InvalidOperationException(ApiKeyChecks.OutsideHandler.Format(what));
        if (context.Scope.Key is null || (write && !context.DeclaresWrite))
        {
            throw new InvalidOperationException(ApiKeyChecks.OutsideScope.Format(context.Descriptor.Name, what,
                context.Scope.Key is null ? "in no scope" : "without declaring a write",
                write ? "issue and revoke keys in a scope's write (IScopedOperation or CallerScoped, Effects.Write)" : "list keys from an operation in the scope"));
        }
        return context;
    }

    private sealed class KeyRow
    {
        public Guid Id { get; init; }
        public string Prefix { get; init; } = "";
        public string[] Access { get; init; } = [];
        public string IssuedBy { get; init; } = "";
        public DateTimeOffset IssuedAt { get; init; }
        public DateTimeOffset? ExpiresAt { get; init; }
        public DateTimeOffset? RevokedAt { get; init; }
        public DateTimeOffset? LastUsedAt { get; init; }
        public string? Holder { get; init; }
    }
}

/// <summary>Levee's key unit's read of a presented key, and its hourly record of use.</summary>
internal sealed class PostgresApiKeyStore(DbContext db) : IApiKeyStore
{
    private string Schema => db.LeveeSchemaName();

    public async Task<StoredApiKey?> ResolveAsync(string lead, string prefix, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<StoredRow>(FormattableStringFactory.Create(
            $"select id as \"Id\", hash as \"Hash\", scope_key as \"ScopeKey\", access as \"Access\", holder as \"Holder\", last_used_at as \"LastUsedAt\" "
            + $"from {Schema}.levee_api_key_caller({{0}}, {{1}})", lead, prefix)).ToListAsync(ct);
        return rows is [var row] ? new StoredApiKey(row.Id, row.Hash, row.ScopeKey, row.Access, row.LastUsedAt, row.Holder) : null;
    }

    public Task TouchAsync(Guid id, CancellationToken ct) =>
        db.Database.SqlQuery<int>(FormattableStringFactory.Create($"select 1 as \"Value\" from {Schema}.levee_api_key_touch({{0}})", id)).SingleAsync(ct);

    private sealed class StoredRow
    {
        public Guid Id { get; init; }
        public byte[] Hash { get; init; } = [];
        public string ScopeKey { get; init; } = "";
        public string[] Access { get; init; } = [];
        public string? Holder { get; init; }
        public DateTimeOffset? LastUsedAt { get; init; }
    }
}

internal static class ApiKeyChecks
{
    private const string Area = "Security";

    public static readonly RunTimeCheck OutsideHandler = new(Area,
        "IApiKeys was asked to {0} outside an operation's handler (an access policy, an admission, a task left running), where no unit of work holds it to a write. "
        + "Fix: issue, revoke and list keys in the handler of the scope's operation, awaited before it returns.");

    public static readonly RunTimeCheck OutsideScope = new(Area,
        "{0} asked IApiKeys to {1} {2}: a key is a scope's. Fix: {3}.");

    public static readonly RunTimeCheck ListCached = new(Area,
        "{0} listed API keys from a [Cached] read, and a key's last use is recorded outside any write's generation, so a kept answer would go stale. "
        + "Fix: take [Cached] off the read.");
}
