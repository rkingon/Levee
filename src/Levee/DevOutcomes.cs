using System.Reflection;
using System.Text;

namespace Levee;

/// <summary>
/// How a call ended, as its dev trace says it: ok, refused (any failure a caller is answered that isn't a bug or the store's
/// unavailability) or failed; who refused it; and, for a bug that was one of Levee's own checks, which check and its fix.
/// A failure's own message may be anyone's words (a handler's, a policy's, a JSON reader's about the input, a remote's problem,
/// an internal failure a handler forwarded with words of its own), so the only one it carries is that of a bug this call
/// threw, which the dispatcher wrote as it caught it.
/// </summary>
internal static class DevOutcomes
{
    // code: the failure's code as the metric bounds it, one the catalog doesn't know being _OTHER.
    public static DevOutcome Of(Error? error, string? code, string? rule, Exception? threw)
    {
        if (error is null)
        {
            return new DevOutcome(DevStatus.Ok, null, null, null, null);
        }
        var status = error.Kind is ErrorKind.Internal or ErrorKind.Unavailable ? DevStatus.Failed : DevStatus.Refused;
        if (error.Kind != ErrorKind.Internal || threw is null)
        {
            return new DevOutcome(status, code, rule, null, null);
        }
        var check = DevChecks.Find(threw);
        return new DevOutcome(status, code, check?.Rule ?? rule, check?.Fix, error.Message,
            threw.GetType().FullName is { Length: <= DevShapes.TypeName } thrown ? thrown : null);
    }
}

/// <summary>
/// Which of Levee's checks (<see cref="RunTimeCheck"/>, <see cref="StartupCheck"/>) an exception is, told where it was made:
/// while a dev sink lives, each message a check formats is kept against the check, by the string itself, which an exception
/// made from it carries as its <see cref="Exception.Message"/>. Never read from what an exception's text says: a message that
/// isn't one a check formatted (composed from several, or wrapped) names no check. Its rule is the field that declares it
/// (<c>ProcessChecks.StepSentTwice</c>) and its fix the declared one, each hole "…" as the reference pages show it.
/// </summary>
internal static class DevChecks
{
    internal sealed record Found(string Rule, string? Fix);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<string, object> Made = [];

    private static readonly Lazy<Dictionary<object, Found>> Declared = new(Read);

    private const string FixMark = "Fix: ";

    /// <summary><paramref name="message"/>, as <paramref name="check"/> formatted it: kept against it only while a sink lives.</summary>
    public static string Formatted(object check, string message)
    {
        if (DevCapture.On)
        {
            Made.AddOrUpdate(message, check);
        }
        return message;
    }

    /// <summary>The check <paramref name="exception"/>, or an exception inside it, was made from; null where none was.</summary>
    public static Found? Find(Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (Made.TryGetValue(e.Message, out var check) && Declared.Value.TryGetValue(check, out var found))
            {
                return found;
            }
        }
        return null;
    }

    private static Dictionary<object, Found> Read()
    {
        var checks = new Dictionary<object, Found>(ReferenceEqualityComparer.Instance);
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name is { } name && (name == "Levee" || name.StartsWith("Levee.", StringComparison.Ordinal))))
        {
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                types = [.. e.Types.OfType<Type>()];
            }
            // An open generic's fields can't be read, and a check declared there is a closed type's instance, never this one.
            foreach (var type in types.Where(t => !t.ContainsGenericParameters))
            {
                foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                    .Where(f => f.FieldType == typeof(RunTimeCheck) || f.FieldType == typeof(StartupCheck)))
                {
                    (object Check, string Format)? declared = field.GetValue(null) switch
                    {
                        RunTimeCheck run => (run, run.Message),
                        StartupCheck start => (start, start.Message),
                        _ => null,
                    };
                    if (declared is var (check, format))
                    {
                        var shown = Shown(format);
                        var at = shown.LastIndexOf(FixMark, StringComparison.Ordinal);
                        checks.TryAdd(check, new Found($"{type.Name}.{field.Name}", at < 0 ? null : shown[(at + FixMark.Length)..]));
                    }
                }
            }
        }
        return checks;
    }

    /// <summary>A composite format as the reference pages show it: each hole "…", each doubled brace one.</summary>
    internal static string Shown(string format)
    {
        var shown = new StringBuilder(format.Length);
        for (var i = 0; i < format.Length; i++)
        {
            var c = format[i];
            if (c is '{' or '}' && i + 1 < format.Length && format[i + 1] == c)
            {
                shown.Append(c);
                i++;
            }
            else if (c == '{' && format.IndexOf('}', i) is var close and > 0)
            {
                shown.Append('…');
                i = close;
            }
            else
            {
                shown.Append(c);
            }
        }
        return shown.ToString();
    }
}
