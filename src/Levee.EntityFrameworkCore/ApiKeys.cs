using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// API keys through Levee's functions, in the operation's own transaction: a scope's write issues and revokes its own keys, a
/// scope's read lists them, and the runtime role reaches the table not at all.
/// </summary>
internal sealed class PostgresApiKeys<TContext>(TContext db, CurrentOperation current, LeveeOptions options, OperationCatalog catalog) : IApiKeys
    where TContext : DbContext
{
    private string Schema => db.LeveeSchemaName();

    public async Task<Result<IssuedApiKey>> IssueAsync(Guid id, IReadOnlyCollection<string> access, DateTimeOffset? expiresAt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        var context = InScope("issue an API key", write: true);
        // A wire's array can carry a null its type says it can't.
        if (access.Any(string.IsNullOrWhiteSpace))
        {
            return Error.Validation(LeveeErrors.AccessUnknown, "An access word is blank.");
        }
        var words = access.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var declared = catalog.All.Select(o => o.Access).ToHashSet(StringComparer.Ordinal);
        var unknown = words.FirstOrDefault(w => !declared.Contains(w));
        if (words.Length == 0 || unknown is not null)
        {
            return Error.Validation(LeveeErrors.AccessUnknown, unknown is null ? "A key is issued for at least one access word." : $"No operation declares the access '{unknown}'.");
        }
        if (Held(context) is { } held && words.FirstOrDefault(w => !held.Contains(w)) is { } beyond)
        {
            return Error.Forbidden(LeveeErrors.AccessBeyondIssuer, $"The caller doesn't hold '{beyond}', so it can't issue a key that does.");
        }
        var (prefix, key, hash) = ApiKeyText.Make();
        await db.Database.SqlQuery<int>(FormattableStringFactory.Create(
            $"select 1 as \"Value\" from {Schema}.levee_api_key_issue({{0}}, {{1}}, {{2}}, {{3}}, {{4}})",
            id, prefix, hash, words, expiresAt?.ToUniversalTime())).SingleAsync(ct);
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
            + $"expires_at as \"ExpiresAt\", revoked_at as \"RevokedAt\", last_used_at as \"LastUsedAt\" from {Schema}.levee_api_key_list()")).ToListAsync(ct);
        return [.. rows.Select(r => new ApiKey(r.Id, r.Prefix, r.Access, r.IssuedBy, r.IssuedAt, r.ExpiresAt, r.RevokedAt, r.LastUsedAt))];
    }

    // What the caller itself holds, which a key it issues can't exceed: a member's role here, a credential's own access, both
    // where both are known; null where Levee knows no limit, and the policy's grant of the issuing write is the authority.
    private IReadOnlySet<string>? Held(OperationContext context)
    {
        var held = CredentialLimits.Of(context.Principal);
        if (context.Principal is IMemberPrincipal)
        {
            var role = catalog.All.Select(o => o.Access).Distinct(StringComparer.Ordinal)
                .Where(a => context.Role is { } r && options.Roles.Grants(r, a)).ToHashSet(StringComparer.Ordinal);
            held = CredentialLimits.Intersect(held, role);
        }
        return held;
    }

    private OperationContext InScope(string what, bool write)
    {
        var context = AmbientOperation.Current is OperationContext running && ReferenceEquals(running, current.Context)
            ? running
            : throw new InvalidOperationException(ApiKeyChecks.OutsideHandler.Format(what));
        if (context.Scope.Key is null || (write && context.Scope.ReadOnly))
        {
            throw new InvalidOperationException(ApiKeyChecks.OutsideScope.Format(context.Descriptor.Name, what,
                context.Scope.Key is null ? "in no scope" : "in a read, which commits nothing",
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
    }
}

/// <summary>Levee's key unit's read of a presented key, and its hourly record of use.</summary>
internal sealed class PostgresApiKeyStore<TContext>(TContext db) : IApiKeyStore
    where TContext : DbContext
{
    private string Schema => db.LeveeSchemaName();

    public async Task<StoredApiKey?> ResolveAsync(string prefix, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<StoredRow>(FormattableStringFactory.Create(
            $"select id as \"Id\", hash as \"Hash\", scope_key as \"ScopeKey\", access as \"Access\", last_used_at as \"LastUsedAt\" "
            + $"from {Schema}.levee_api_key_resolve({{0}})", prefix)).ToListAsync(ct);
        return rows is [var row] ? new StoredApiKey(row.Id, row.Hash, row.ScopeKey, row.Access, row.LastUsedAt) : null;
    }

    public Task TouchAsync(Guid id, CancellationToken ct) =>
        db.Database.SqlQuery<int>(FormattableStringFactory.Create($"select 1 as \"Value\" from {Schema}.levee_api_key_touch({{0}})", id)).SingleAsync(ct);

    private sealed class StoredRow
    {
        public Guid Id { get; init; }
        public byte[] Hash { get; init; } = [];
        public string ScopeKey { get; init; } = "";
        public string[] Access { get; init; } = [];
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
