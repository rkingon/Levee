namespace Levee.IntegrationTests;

/// <summary>A scope's client's access changed in its write: words to add and words to remove.</summary>
[Operation("identity.clients_change", "keys", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ChangeProbeClient(Guid Id, string Scope, IReadOnlyList<string> Add, IReadOnlyList<string> Remove) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class ChangeProbeClientHandler(IRegisteredClients clients) : IOperationHandler<ChangeProbeClient, bool>
{
    public Task<Result<bool>> HandleAsync(ChangeProbeClient operation, OperationContext context, CancellationToken ct) =>
        clients.ChangeAccessAsync(operation.Id, operation.Add, operation.Remove, ct);
}

/// <summary>A scope's read that tries to change a client's access, which commits nothing.</summary>
[Operation("identity.clients_change_from_read", "keys")]
public sealed record ChangeClientFromRead(Guid Id, string Scope) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class ChangeClientFromReadHandler(IRegisteredClients clients) : IOperationHandler<ChangeClientFromRead, string>
{
    public Task<Result<string>> HandleAsync(ChangeClientFromRead operation, OperationContext context, CancellationToken ct) =>
        Misuse.RefusalAsync(() => clients.ChangeAccessAsync(operation.Id, ["integration"], [], ct));
}

/// <summary>An organization's client's access changed by its member at its level.</summary>
[Operation("identity.org_clients_change", "member.read", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ChangeOrgProbeClient(Guid Id, string Organization, IReadOnlyList<string> Add, IReadOnlyList<string> Remove) : IOperation<bool>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class ChangeOrgProbeClientHandler(IRegisteredClients clients) : IOperationHandler<ChangeOrgProbeClient, bool>
{
    public Task<Result<bool>> HandleAsync(ChangeOrgProbeClient operation, OperationContext context, CancellationToken ct) =>
        clients.ChangeAccessAsync(operation.Id, operation.Add, operation.Remove, ct);
}

/// <summary>A client's access changed by the platform at the scope key, the parent or the holder its operation names.</summary>
[Operation("identity.named_client_change", "platform-credentials", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record NamedClientChange(Guid Id, string? Scope, string? Parent, IReadOnlyList<string> Add, IReadOnlyList<string> Remove, string? Holder = null)
    : IOperation<bool>;

internal sealed class NamedClientChangeHandler(IRegisteredClients clients) : IOperationHandler<NamedClientChange, bool>
{
    public Task<Result<bool>> HandleAsync(NamedClientChange operation, OperationContext context, CancellationToken ct) =>
        clients.ChangeAccessAsync(operation.Parent is { } parent ? CredentialTarget.AtParent(parent)
            : operation.Holder is { } holder ? CredentialTarget.HolderIn(operation.Scope!, holder) : CredentialTarget.Scope(operation.Scope!),
            operation.Id, operation.Add, operation.Remove, ct);
}

/// <summary>What the word-reading admissions were asked, the changes each commits as it's asked, and the words each refuses.</summary>
internal static class AdmittingWords
{
    /// <summary>Client id → each admission asked, the words it was asked for, in order.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Collections.Concurrent.ConcurrentQueue<string>> Asked = new();

    /// <summary>Client id → the owner's connection and the SQL each admission commits before it answers, one per admission.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Collections.Concurrent.ConcurrentQueue<(string Owner, string Sql)>> Changing = new();

    /// <summary>Client id → a word whose asking it refuses.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Refusing = new();

    public static async Task<bool> AdmitAsync(string client, IReadOnlyList<string> access, CancellationToken ct)
    {
        Asked.GetOrAdd(client, _ => new()).Enqueue(string.Join(' ', access.Order(StringComparer.Ordinal)));
        if (Changing.TryGetValue(client, out var changes) && changes.TryDequeue(out var change))
        {
            await using var connection = new Npgsql.NpgsqlConnection(change.Owner);
            await connection.OpenAsync(ct);
            await using var command = new Npgsql.NpgsqlCommand(change.Sql, connection);
            await command.ExecuteNonQueryAsync(ct);
        }
        return !(Refusing.TryGetValue(client, out var refused) && access.Contains(refused));
    }
}

/// <summary>A scope's client's admission that reads the words it's asked for.</summary>
[Operation("identity.admit_client_words", "sign-in", Internal = true)]
public sealed record AdmitClientWords(string Scope, string Client, IReadOnlyList<string> Access) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class AdmitClientWordsHandler : IOperationHandler<AdmitClientWords, bool>
{
    public async Task<Result<bool>> HandleAsync(AdmitClientWords operation, OperationContext context, CancellationToken ct) =>
        await AdmittingWords.AdmitAsync(operation.Client, operation.Access, ct);
}

/// <summary>An organization's client's admission that reads the words it's asked for.</summary>
[Operation("identity.admit_org_client_words", "sign-in", Internal = true, Level = ScopeLevel.Parent)]
public sealed record AdmitOrgClientWords(string Organization, string Client, IReadOnlyList<string> Access) : IOperation<bool>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class AdmitOrgClientWordsHandler : IOperationHandler<AdmitOrgClientWords, bool>
{
    public async Task<Result<bool>> HandleAsync(AdmitOrgClientWords operation, OperationContext context, CancellationToken ct) =>
        await AdmittingWords.AdmitAsync(operation.Client, operation.Access, ct);
}

/// <summary>Levee's store, whose first read of a client commits a change of its access before answering what it read.</summary>
internal sealed class ChangedAfterReadStore(IRegisteredClientStore inner, Func<string, Task> changed) : IRegisteredClientStore
{
    public async Task<StoredClient?> ResolveAsync(string clientId, CancellationToken ct)
    {
        var read = await inner.ResolveAsync(clientId, ct);
        await changed(clientId);
        return read;
    }

    public Task<bool> LiveAsync(Guid id, int generation, CancellationToken ct) => inner.LiveAsync(id, generation, ct);

    public Task<StoredClient?> ActivateAsync(string clientId, IReadOnlyCollection<string> access, int generation, CancellationToken ct) =>
        inner.ActivateAsync(clientId, access, generation, ct);
}
