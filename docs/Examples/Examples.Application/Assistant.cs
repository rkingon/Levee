using System.Globalization;
using Examples.Contracts;
using Levee;

namespace Examples.Application;

// begin-snippet: usage-port
// A draft runs for minutes on an assistant's CLI, outside the platform: the port says what's needed, never what it costs.
[Port(RunsLong = true)]
public interface IAssistant
{
    Task<Result<Draft>> DraftAsync(string prompt, CancellationToken ct);
}

public sealed record Draft(string Text);
// end-snippet

internal sealed record DraftDue(string Tenant, string Prompt);

internal sealed class DraftReply : IProcess<DraftDue>
{
    public async Task RunAsync(DraftDue due, ProcessContext context, CancellationToken ct)
    {
        var drafted = await context.LongStepAsync<IAssistant, Draft>("draft", (assistant, t) => assistant.DraftAsync(due.Prompt, t), ct);
        if (!drafted.IsSuccess)
        {
            throw new InvalidOperationException($"{drafted.Error.Code}: {drafted.Error.Message}");
        }
    }
}

// begin-snippet: usage-read
// A tenant's month of the assistant, a line per meter: its own recorded reports, summed by the database.
internal sealed class AssistantUsageHandler(IUsageRecords usage) : IOperationHandler<AssistantUsage, IReadOnlyList<UsageLine>>
{
    public async Task<Result<IReadOnlyList<UsageLine>>> HandleAsync(AssistantUsage operation, OperationContext context, CancellationToken ct)
    {
        if (!DateTimeOffset.TryParseExact(operation.Month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var from))
        {
            return Error.Validation("assistant.month", "A month is written 2026-11.");
        }
        var totals = await usage.TotalsAsync(from, from.AddMonths(1), ct);
        return Result<IReadOnlyList<UsageLine>>.Success([.. totals.Select(t => new UsageLine(t.Meter, t.Unit, t.Quantity))]);
    }
}
// end-snippet
