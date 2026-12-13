using Examples.Contracts;
using Levee;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Examples.Composition;

// begin-snippet: operation-outcome
// Every refusal of a caller, by its feature: told after the unit of work rolled back, so nothing the refused call wrote can
// take it back with it. It names the caller's subject and the code, never the input.
internal sealed partial class RefusalLog(ILogger<RefusalLog> log) : IOperationOutcome
{
    public Task RecordAsync(OperationOutcome outcome, CancellationToken ct)
    {
        if (outcome.Error is { Kind: ErrorKind.Forbidden } refused)
        {
            Refused(log, outcome.Operation.Name, outcome.Operation.Get<FeatureAttribute>()?.Name, outcome.Principal.Subject, refused.Code);
        }
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Operation} ({Feature}) refused {Subject}: {Code}")]
    private static partial void Refused(ILogger logger, string operation, string? feature, string subject, string code);
}

public static class OutcomeComposition
{
    public static IServiceCollection AddRefusalLog(this IServiceCollection services) => services.AddScoped<IOperationOutcome, RefusalLog>();
}
// end-snippet
