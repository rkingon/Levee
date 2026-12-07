// fires: LEVEE143
// role: Application
using Levee;

namespace Examples.Wrong.Levee143;

[Port]
public interface IQuotes
{
    Task<Result<decimal>> QuoteAsync(string sku, CancellationToken ct);
}

internal sealed record RepriceDue(string Sku);

internal sealed class Reprice : IProcess<RepriceDue>
{
    public async Task RunAsync(RepriceDue due, ProcessContext context, CancellationToken ct)
    {
        // begin-snippet: levee143-wrong
        // Wrong: an ordinary port in a long step, its adapter made outside the unit of work it expects.
        var quoted = await context.LongStepAsync<IQuotes, decimal>("quote", (quotes, t) => quotes.QuoteAsync(due.Sku, t), ct);
        // end-snippet
        _ = quoted;
    }
}
