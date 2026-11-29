// fires: LEVEE003
// role: Domain
using Levee;

namespace Examples.Wrong.Levee003;

public sealed class Invoice : IAggregateRoot
{
    public DateTimeOffset? PaidAt { get; private set; }

    // begin-snippet: levee003-wrong
    public void Pay() => PaidAt = DateTimeOffset.UtcNow;
    // end-snippet
}
