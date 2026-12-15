using System.Text.Json;
using Oxbow;

namespace Levee.Oxbow;

/// <summary>
/// The call a job's row names as its enqueuer (<see cref="OxbowSql.Call"/>), kept in its metadata, never its args: a sealed
/// job's args are encrypted, and the collector reads the row. Only a call id is taken; anything else reads as none.
/// </summary>
internal static class JobCall
{
    public static string? Read(JsonElement metadata) =>
        metadata.ValueKind == JsonValueKind.Object && metadata.TryGetProperty(OxbowSql.Call, out var call) && call.ValueKind == JsonValueKind.String
        && call.GetString() is { Length: 32 } id && id.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f')
            ? id
            : null;
}

/// <summary>
/// Each attempt of a job, a process or an inbound delivery as one call of the dev trace, from where its worker takes it to
/// what it tells Oxbow: nothing where no dev sink lives.
/// </summary>
internal static class DevAttempts
{
    /// <summary>
    /// What a worker told Oxbow, read from how its run ended: <paramref name="stopped"/> where a cancel took effect (its mark
    /// read, before the run or once its token stopped it) or the worker's token stopped it.
    /// </summary>
    public static DevRunEnding Ending(Exception? ending, bool stopped) => ending switch
    {
        _ when stopped => DevRunEnding.Stopped,
        null => DevRunEnding.Completed,
        JobSnoozeException => DevRunEnding.Snoozed,
        JobCancelException => DevRunEnding.Ended,
        JobAttemptSupersededException or AttemptSuperseded => DevRunEnding.Stopped,
        _ => DevRunEnding.Failed,
    };

    /// <summary>A process's name as its job stores it (<c>Acme.Onboard, Acme</c>), read as its type's: <c>Onboard</c>.</summary>
    public static string ProcessName(string stored)
    {
        var type = stored.Split(',', 2)[0].Trim();
        return type[(type.LastIndexOf('.') + 1)..] is { Length: > 0 } name ? name : stored;
    }
}
