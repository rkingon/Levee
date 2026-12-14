using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>A key issued for one of the scope's holders (a source, an agent), by an operation managing every holder's.</summary>
[Operation("identity.keys_issue_for", "keys", Effects = Effects.Write, Idempotency = Idempotency.Conflicts, Holders = Holders.Any)]
public sealed record IssueHolderKey(Guid Id, string Scope, string Holder, IReadOnlyList<string> Access) : IOperation<IssuedProbeKey>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class IssueHolderKeyHandler(IApiKeys keys) : IOperationHandler<IssueHolderKey, IssuedProbeKey>
{
    public async Task<Result<IssuedProbeKey>> HandleAsync(IssueHolderKey operation, OperationContext context, CancellationToken ct)
    {
        var issued = await keys.IssueForAsync(operation.Id, operation.Holder, operation.Access, null, ct);
        return issued.IsSuccess ? new IssuedProbeKey(issued.Value.Id, issued.Value.Prefix, issued.Value.Key) : issued.Error;
    }
}

/// <summary>A key issued for a holder from an operation reaching its own holder's rows alone: a holder's for itself, no one else's.</summary>
[Operation("identity.keys_issue_own", "keys", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record IssueOwnHolderKey(Guid Id, string Scope, string Holder, IReadOnlyList<string> Access) : IOperation<IssuedProbeKey>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class IssueOwnHolderKeyHandler(IApiKeys keys) : IOperationHandler<IssueOwnHolderKey, IssuedProbeKey>
{
    public async Task<Result<IssuedProbeKey>> HandleAsync(IssueOwnHolderKey operation, OperationContext context, CancellationToken ct)
    {
        var issued = await keys.IssueForAsync(operation.Id, operation.Holder, operation.Access, null, ct);
        return issued.IsSuccess ? new IssuedProbeKey(issued.Value.Id, issued.Value.Prefix, issued.Value.Key) : issued.Error;
    }
}

/// <summary>Every key of the scope, each holder's too.</summary>
[Operation("identity.keys_list_every", "keys", Holders = Holders.Any)]
public sealed record ListEveryKey(string Scope) : IOperation<IReadOnlyList<ProbeKey>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class ListEveryKeyHandler(IApiKeys keys) : IOperationHandler<ListEveryKey, IReadOnlyList<ProbeKey>>
{
    public async Task<Result<IReadOnlyList<ProbeKey>>> HandleAsync(ListEveryKey operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<ProbeKey>>.Success([.. (await keys.ListAsync(ct)).Select(k => new ProbeKey(k.Id, k.Prefix, k.Access, k.LastUsedAt, k.RevokedAt, k.Holder))]);
}

/// <summary>
/// A note written as its caller's holder, the one Levee carries (<c>context.Scope.Holder</c>); or, the wrong shape, as the holder its
/// input names, <paramref name="Source"/>, which the table's holder policy refuses for any but the caller's own.
/// </summary>
[Operation("identity.held_note", "integration", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record WriteHeldNote(string Scope, string Body, string? Source = null) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class WriteHeldNoteHandler(IHeldNotes notes) : IOperationHandler<WriteHeldNote, string>
{
    public async Task<Result<string>> HandleAsync(WriteHeldNote operation, OperationContext context, CancellationToken ct)
    {
        var holder = operation.Source ?? context.Scope.Holder;
        await notes.AddAsync(context.Scope.Key!, holder, operation.Body, ct);
        return holder ?? "none";
    }
}

/// <summary>The scope's notes its caller may see.</summary>
[Operation("identity.held_notes", "integration")]
public sealed record ReadHeldNotes(string Scope) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class ReadHeldNotesHandler(IHeldNotes notes) : IOperationHandler<ReadHeldNotes, string>
{
    public async Task<Result<string>> HandleAsync(ReadHeldNotes operation, OperationContext context, CancellationToken ct) => await notes.SeenAsync(ct);
}

[Port]
public interface IHeldNotes
{
    Task AddAsync(string scope, string? holder, string body, CancellationToken ct);

    Task<string> SeenAsync(CancellationToken ct);
}

/// <summary>No filter of its own: the table's scope and holder policies are the filter.</summary>
[Adapter]
internal sealed class EfHeldNotes(Sample.Adapters.SampleDbContext db) : IHeldNotes
{
    public const string Table = "held_notes";

    public static string Sql { get; } = $"""
        create table {Table} ("Id" uuid primary key default gen_random_uuid(), "Project" text not null, "Holder" text, "Body" text not null);
        {EntityFrameworkCore.LeveeSchema.Isolation(Table, "Project")}
        {EntityFrameworkCore.LeveeSchema.HolderIsolation(Table, "Holder")}
        {EntityFrameworkCore.LeveeSchema.Grants("app")}
        """;

    public Task AddAsync(string scope, string? holder, string body, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""insert into held_notes ("Project", "Holder", "Body") values ({scope}, {holder}, {body})""", ct);

    public Task<string> SeenAsync(CancellationToken ct) =>
        db.Database.SqlQuery<string>($"""select coalesce(string_agg("Body", ',' order by "Body"), '') as "Value" from held_notes""").SingleAsync(ct);
}
