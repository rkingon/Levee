using System.Globalization;
using System.Text;

namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee dev trace</c> as a person reads it: a line a call, newest first, a refusal's rule and fix beneath it; one
/// call whole (its steps against its start, its SQL and the role each statement ran as, what it enqueued, how it ended, and
/// the attempts of the jobs it enqueued). What an agent reads is <c>--json</c>, the collector's records as served.
/// </summary>
internal static class DevTraceText
{
    public static string List(IReadOnlyList<DevTrace> traces, TimeZoneInfo zone)
    {
        if (traces.Count == 0)
        {
            return "No calls yet: the collector keeps each call a Host dotnet levee dev runs makes, as it ends.";
        }
        var text = new StringBuilder();
        foreach (var trace in traces)
        {
            Line(text, trace, zone);
            Ended(text, trace.Outcome, "    ");
        }
        return text.ToString().TrimEnd();
    }

    public static string One(DevTrace trace, IReadOnlyList<DevTrace> linked, TimeZoneInfo zone)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{trace.Operation}  {Status(trace.Outcome.Status)}  {Ms(trace.DurationMs)}\n");
        Field(text, "call", trace.CallId);
        if (trace.LinkedCallId is { } from)
        {
            Field(text, "linked", $"{from} (the call that enqueued it)");
        }
        Field(text, "kind", $"{Word(trace.Kind)}, by {trace.Entry}");
        Field(text, "caller", Caller(trace.Principal));
        Field(text, "at", TimeZoneInfo.ConvertTime(trace.StartedAt, zone).ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture));
        if (trace.TraceId is { } traceId)
        {
            Field(text, "trace", trace.SpanId is { } span ? $"{traceId} span {span}" : traceId);
        }
        if (trace.Steps.Count > 0)
        {
            text.Append("\nsteps\n");
            foreach (var step in trace.Steps)
            {
                var offset = (step.At - trace.StartedAt).TotalMilliseconds;
                var said = step.Call is { } call
                    ? $"{call.Provider}.{call.Action} {(call.Replayed == true ? "replayed" : Word(call.Disposition))}{(call.Status is { } status ? $" {status}" : "")}"
                    : step.Detail;
                text.Append(string.Create(CultureInfo.InvariantCulture, $"  +{Ms(offset),-9} {Word(step.Name),-10} {Ms(step.DurationMs),9}  {said}").TrimEnd()).Append('\n');
            }
        }
        if (trace.Sql.Count > 0)
        {
            text.Append("\nsql\n");
            foreach (var statement in trace.Sql)
            {
                var rows = statement.Rows is { } count ? $"{count} row{(count == 1 ? "" : "s")}" : "";
                var role = statement.Role is { } named ? $"as {named}  " : "";
                text.Append(CultureInfo.InvariantCulture, $"  {Ms(statement.DurationMs),9}  {rows,-9}  {role}{statement.Text ?? "(text left out: not one Levee can strip of its values)"}\n");
            }
        }
        if (trace.Enqueued.Count > 0)
        {
            text.Append("\nenqueued\n");
            foreach (var each in trace.Enqueued)
            {
                text.Append(CultureInfo.InvariantCulture, $"  {each.Kind} {each.Name}\n");
            }
        }
        text.Append(CultureInfo.InvariantCulture, $"\noutcome  {Status(trace.Outcome.Status)}{(trace.Outcome.ErrorCode is { } code ? $"  {code}" : "")}\n");
        Ended(text, trace.Outcome, "  ", withCode: false);
        if (linked.Count > 0)
        {
            text.Append("\nlinked to it (the attempts of what it enqueued)\n");
            foreach (var each in linked)
            {
                text.Append("  ");
                Line(text, each, zone);
            }
        }
        return text.ToString().TrimEnd();
    }

    private static void Line(StringBuilder text, DevTrace trace, TimeZoneInfo zone)
    {
        var at = TimeZoneInfo.ConvertTime(trace.StartedAt, zone).ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        text.Append(CultureInfo.InvariantCulture,
            $"{at}  {trace.CallId}  {Status(trace.Outcome.Status),-7} {Ms(trace.DurationMs),9}  {Word(trace.Kind),-9} {trace.Operation}  ({trace.Entry}, {Caller(trace.Principal)})");
        if (trace.LinkedCallId is { } from)
        {
            text.Append(CultureInfo.InvariantCulture, $"  linked to {from}");
        }
        text.Append('\n');
    }

    private static void Ended(StringBuilder text, DevOutcome outcome, string indent, bool withCode = true)
    {
        if (outcome.Status == DevStatus.Ok)
        {
            return;
        }
        var said = string.Join(" · ", new[] { withCode ? outcome.ErrorCode : null, outcome.Rule }.OfType<string>());
        if (said.Length > 0)
        {
            text.Append(indent).Append(said).Append('\n');
        }
        if (outcome.Message is { } message)
        {
            text.Append(indent).Append(message).Append('\n');
        }
        if (outcome.Thrown is { } thrown)
        {
            text.Append(indent).Append("threw ").Append(thrown).Append('\n');
        }
        if (outcome.Fix is { } fix)
        {
            text.Append(indent).Append("Fix: ").Append(fix).Append('\n');
        }
    }

    private static void Field(StringBuilder text, string name, string value) =>
        text.Append(CultureInfo.InvariantCulture, $"{name,-8} {value}\n");

    private static string Caller(DevPrincipal principal) =>
        string.Join(" ", new[] { Word(principal.Kind), principal.Subject, principal.Scope is { } scope ? $"in {scope}" : null,
            principal.Holder is { } holder ? $"holding {holder}" : null }.OfType<string>());

    private static string Status(DevStatus status) => Word(status);

    private static string Ms(double ms) => ms.ToString(ms < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) + "ms";

    /// <summary>An enum's value as the JSON writes it: camelCase.</summary>
    private static string Word<T>(T value)
        where T : struct, Enum
    {
        var name = value.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }
}
