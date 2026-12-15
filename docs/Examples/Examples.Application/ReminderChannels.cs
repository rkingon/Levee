using Levee;

namespace Examples.Application;

// begin-snippet: port-many
// Every channel a deployment offers serves at once, each by its name: which one a reminder goes by is the member's own
// choice, read per call, so the set is asked for one by name, never located.
[Port(Many = true, OfferedBy = "Reminders:Channels")]
public interface IReminderChannels
{
    Task<Result<Unit>> RemindAsync(string address, string text, CancellationToken ct);
}

internal sealed class ReminderRouter(IAdapters<IReminderChannels> channels)
{
    public Task<Result<Unit>> RemindAsync(string channel, string address, string text, CancellationToken ct) =>
        channels.Names.Contains(channel)
            ? channels.Get(channel).RemindAsync(address, text, ct)
            : Task.FromResult<Result<Unit>>(Error.Validation("reminders.channel", $"Reminders aren't sent by {channel} here."));
}
// end-snippet
