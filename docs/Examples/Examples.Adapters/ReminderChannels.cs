using Examples.Application;
using Levee;

namespace Examples.Adapters;

// A deployment trying reminders before it has a vendor: answered as a channel would, nothing sent. Registered only where
// Reminders:Channels offers it.
[Adapter("sandbox")]
internal sealed class SandboxReminderChannel : IReminderChannels
{
    public Task<Result<Unit>> RemindAsync(string address, string text, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}
