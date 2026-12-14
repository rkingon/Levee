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
    public static DevAttempt? Of(Dispatcher dispatcher, JsonElement metadata) =>
        DevCapture.On && dispatcher.Dev is not null ? new DevAttempt(DevShapes.NewId(), JobCall.Read(metadata)) : null;

    /// <summary>What a worker told Oxbow, as an attempt's outcome: a snooze is no failure; a cancel ends it refused; the rest failed.</summary>
    public static DevOutcome Outcome(Exception? ending, string? code = null) => ending switch
    {
        null or JobSnoozeException => new DevOutcome(DevStatus.Ok, null, null, null, null),
        JobCancelException => new DevOutcome(DevStatus.Refused, code, null, null, null),
        JobAttemptSupersededException or AttemptSuperseded => new DevOutcome(DevStatus.Failed, LeveeErrors.Cancelled, null, null, null),
        _ => new DevOutcome(DevStatus.Failed, code, null, null, null),
    };

    /// <summary>A process's name as its job stores it (<c>Acme.Onboard, Acme</c>), read as its type's: <c>Onboard</c>.</summary>
    public static string ProcessName(string stored)
    {
        var type = stored.Split(',', 2)[0].Trim();
        return type[(type.LastIndexOf('.') + 1)..] is { Length: > 0 } name ? name : stored;
    }
}
