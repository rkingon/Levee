using Examples.Application;
using Examples.Contracts;
using Levee;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Composition;

// begin-snippet: outliving-record-sender
// Composition: the record sent through the Dispatcher as the system, made here and handed to nothing, in a unit of work
// of its own that commits before the restore goes on.
internal sealed class DispatchedRestoreLog(Dispatcher dispatcher) : IRestoreLog
{
    private static readonly SystemPrincipal Bookkeeping = new("restore-log");

    public Task<Result<Unit>> AttemptedAsync(RecordRestoreAttempt attempt, CancellationToken ct) => dispatcher.SendAsync(attempt, Bookkeeping, ct);
}

public static class RestoreComposition
{
    public static IServiceCollection AddRestoreLog(this IServiceCollection services) => services.AddScoped<IRestoreLog, DispatchedRestoreLog>();
}
// end-snippet
