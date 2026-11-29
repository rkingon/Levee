// fires: LEVEE115
// role: Application
using Levee;

namespace Examples.Wrong.Levee115;

// begin-snippet: levee115-wrong
// Read back on every run, Cents is multiplied again: what's stored isn't what's read.
internal sealed record ChargeDue(int Cents)
{
    public int Cents { get; init; } = Cents * 100;
}

internal sealed class Charge : IProcess<ChargeDue>
{
    public Task RunAsync(ChargeDue due, ProcessContext context, CancellationToken ct) => Task.CompletedTask;
}
// end-snippet
