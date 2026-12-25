// fires: LEVEE145
// role: Adapter
using Levee;

namespace Examples.Wrong.Levee145;

[Meter("assistant.tokens.input", "{token}")]
internal sealed class Tokens(IUsage usage)
{
    // begin-snippet: levee145-wrong
    // Wrong: a meter the adapter doesn't declare, so nothing says its unit, and a dashboard keyed by it counts a name no one declared.
    public Task<Result<Unit>> CountAsync(long tokens, CancellationToken ct) =>
        usage.RecordAsync("assistant.tokens", tokens, ct);
    // end-snippet
}
