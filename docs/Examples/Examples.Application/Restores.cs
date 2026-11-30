using Examples.Contracts;
using Examples.Domain;
using Levee;

namespace Examples.Application;

public interface IRestoreAttempts : IRepository<RestoreAttempt>
{
    void Add(RestoreAttempt attempt);
}

// begin-snippet: outliving-record-port
// What the handler takes: sending the record is the composing code's, so it commits in a unit of work of its own.
public interface IRestoreLog
{
    Task<Result<Unit>> AttemptedAsync(RecordRestoreAttempt attempt, CancellationToken ct);
}
// end-snippet

// begin-snippet: outliving-record-handler
internal sealed class RestoreNotesHandler(IRestoreLog log, INotes notes) : IOperationHandler<RestoreNotes, int>
{
    public async Task<Result<int>> HandleAsync(RestoreNotes operation, OperationContext context, CancellationToken ct)
    {
        // First, and committed on its own: whatever the restore comes to, the attempt stays.
        var logged = await log.AttemptedAsync(new RecordRestoreAttempt(context.NewId(), operation.Tenant, operation.Export, operation.Lines.Count,
            context.Principal.Subject), ct);
        if (!logged.IsSuccess)
        {
            return logged.Error;
        }
        foreach (var line in operation.Lines)
        {
            if (line.Length > Note.MaxLength)
            {
                // Rolls back every note this restore added, and none of the attempt.
                return Error.Validation("notes.too_long", $"A note holds at most {Note.MaxLength} characters.");
            }
            await notes.AddAsync(Note.Create(context.NewId(), operation.Tenant, line, context.Now), ct);
        }
        return operation.Lines.Count;
    }
}

internal sealed class RecordRestoreAttemptHandler(IRestoreAttempts attempts) : IOperationHandler<RecordRestoreAttempt, Unit>
{
    public Task<Result<Unit>> HandleAsync(RecordRestoreAttempt operation, OperationContext context, CancellationToken ct)
    {
        attempts.Add(RestoreAttempt.Record(operation.Id, operation.Tenant, operation.Export, operation.Lines, operation.TriedBy, context.Now));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}
// end-snippet
