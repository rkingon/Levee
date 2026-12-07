using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// Registered clients through Levee's functions, in the operation's own transaction: a scope's write issues and revokes its own
/// clients, so a write rolled back leaves no client anywhere; a scope's read lists them; the runtime role reaches the table not at all.
/// </summary>
internal sealed class PostgresRegisteredClients<TContext>(TContext db, CurrentOperation current, LeveeOptions options, OperationCatalog catalog) : IRegisteredClients
    where TContext : DbContext
{
    private string Schema => db.LeveeSchemaName();

    public async Task<Result<IssuedClient>> IssueAsync(Guid id, IReadOnlyCollection<string> access, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        var context = InScope("register a client", write: true);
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
            return Error.Validation(LeveeErrors.AccessUnknown, unknown is null ? "A client is registered for at least one access word." : $"No operation declares the access '{unknown}'.");
        }
        if (CredentialLimits.HeldBy(context, catalog, options) is { } held && words.FirstOrDefault(w => !held.Contains(w)) is { } beyond)
        {
            return Error.Forbidden(LeveeErrors.AccessBeyondIssuer, $"The caller doesn't hold '{beyond}', so it can't register a client that does.");
        }
        var (clientId, secret, hash) = ClientText.Make();
        await db.Database.SqlQuery<int>(FormattableStringFactory.Create(
            $"select 1 as \"Value\" from {Schema}.levee_registered_client_issue({{0}}, {{1}}, {{2}}, {{3}})", id, clientId, hash, words)).SingleAsync(ct);
        return new IssuedClient(id, clientId, secret);
    }

    public async Task<bool> RevokeAsync(Guid id, CancellationToken ct)
    {
        InScope("revoke a client", write: true);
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
        var rows = await db.Database.SqlQuery<ClientRow>(FormattableStringFactory.Create(
            $"select id as \"Id\", client_id as \"ClientId\", access as \"Access\", issued_by as \"IssuedBy\", issued_at as \"IssuedAt\", "
            + $"activated_at as \"ActivatedAt\", revoked_at as \"RevokedAt\" from {Schema}.levee_registered_client_list()")).ToListAsync(ct);
        return [.. rows.Select(r => new RegisteredClient(r.Id, r.ClientId, r.Access, r.IssuedBy, r.IssuedAt, r.ActivatedAt, r.RevokedAt))];
    }

    private OperationContext InScope(string what, bool write)
    {
        var context = AmbientOperation.Current is OperationContext running && ReferenceEquals(running, current.Context)
            ? running
            : throw new InvalidOperationException(RegisteredClientChecks.OutsideHandler.Format(what));
        if (context.Scope.Key is null || (write && context.Scope.ReadOnly))
        {
            throw new InvalidOperationException(RegisteredClientChecks.OutsideScope.Format(context.Descriptor.Name, what,
                context.Scope.Key is null ? "in no scope" : "in a read, which commits nothing",
                write ? "register and revoke clients in a scope's write (IScopedOperation or CallerScoped, Effects.Write)" : "list clients from an operation in the scope"));
        }
        return context;
    }

    private sealed class ClientRow
    {
        public Guid Id { get; init; }
        public string ClientId { get; init; } = "";
        public string[] Access { get; init; } = [];
        public string IssuedBy { get; init; } = "";
        public DateTimeOffset IssuedAt { get; init; }
        public DateTimeOffset? ActivatedAt { get; init; }
        public DateTimeOffset? RevokedAt { get; init; }
    }
}

/// <summary>Levee's clients unit's reads of a registered client, and its activation.</summary>
internal sealed class PostgresRegisteredClientStore<TContext>(TContext db) : IRegisteredClientStore
    where TContext : DbContext
{
    private string Schema => db.LeveeSchemaName();

    public Task<StoredClient?> ResolveAsync(string clientId, CancellationToken ct) => RowAsync("levee_registered_client_resolve", clientId, ct);

    public Task<StoredClient?> ActivateAsync(string clientId, CancellationToken ct) => RowAsync("levee_registered_client_activate", clientId, ct);

    public Task<bool> LiveAsync(Guid id, CancellationToken ct) =>
        db.Database.SqlQuery<bool>(FormattableStringFactory.Create($"select {Schema}.levee_registered_client_live({{0}}) as \"Value\"", id)).SingleAsync(ct);

    private async Task<StoredClient?> RowAsync(string function, string clientId, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<StoredRow>(FormattableStringFactory.Create(
            $"select id as \"Id\", hash as \"Hash\", scope_key as \"ScopeKey\", access as \"Access\" from {Schema}.{function}({{0}})", clientId)).ToListAsync(ct);
        return rows is [var row] ? new StoredClient(row.Id, row.Hash, row.ScopeKey, row.Access) : null;
    }

    private sealed class StoredRow
    {
        public Guid Id { get; init; }
        public byte[] Hash { get; init; } = [];
        public string ScopeKey { get; init; } = "";
        public string[] Access { get; init; } = [];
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
