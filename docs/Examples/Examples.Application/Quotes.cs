using System.Globalization;
using Examples.Contracts;
using Levee;

namespace Examples.Application;

// begin-snippet: billed-sends-read
// Acme's invoice, reconciled: every quote Levee recorded in the month, in this tenant's scope, that may have reached Acme.
internal sealed class BilledQuotesHandler(IBilledSends sends) : IOperationHandler<BilledQuotes, IReadOnlyList<BilledQuoteView>>
{
    public async Task<Result<IReadOnlyList<BilledQuoteView>>> HandleAsync(BilledQuotes operation, OperationContext context, CancellationToken ct)
    {
        if (!DateTimeOffset.TryParseExact(operation.Month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var from))
        {
            return Error.Validation("quotes.month", "A month is written 2026-11.");
        }
        var billed = await sends.ListAsync(from, from.AddMonths(1), ct);
        return Result<IReadOnlyList<BilledQuoteView>>.Success([.. billed
            .Where(s => s.Provider == "acme_quotes" && s.MayHaveReached)
            .Select(s => new BilledQuoteView(s.Id, s.At, s.Operation, s.Outcome.ToString()))]);
    }
}
// end-snippet
