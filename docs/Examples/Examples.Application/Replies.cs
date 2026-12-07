using Levee;

namespace Examples.Application;

// begin-snippet: stream-port
// A model's reply as it's written: its text, a piece at a time, and nothing of the vendor that writes it.
[Port]
public interface IReplies
{
    Task<Result<IAsyncEnumerable<string>>> ReplyAsync(string prompt, CancellationToken ct);
}
// end-snippet
