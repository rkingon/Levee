using System.Reflection;

namespace Levee.Testing;

/// <summary>
/// Levee's own failures as Levee makes them, for a test's fake (a port's, a drain's, a stream's) to hand back: each code of
/// <see cref="LeveeErrors"/> with the kind it always fails as, and the dispatcher's bug answer, which no app's code can make.
/// Levee.Testing alone, which nothing that ships references, so production code still can't forge what the dispatcher decides.
/// </summary>
public static class LeveeRefusals
{
    private static readonly Dictionary<string, ErrorKind> Kinds = typeof(LeveeErrors)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(f => f.IsLiteral && f.GetCustomAttribute<LeveeCodeAttribute>() is not null && LeveeErrors.All.Contains((string)f.GetRawConstantValue()!))
        .ToDictionary(f => (string)f.GetRawConstantValue()!, f => f.GetCustomAttribute<LeveeCodeAttribute>()!.Kind, StringComparer.Ordinal);

    /// <summary>
    /// <paramref name="code"/>, one of <see cref="LeveeErrors"/> an operation fails with, as the kind Levee always answers it as,
    /// so a fake never hands back a shape production doesn't. <see cref="LeveeErrors.Internal"/> is <see cref="Internal"/>'s.
    /// </summary>
    public static Error Of(string code, string? message = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        if (code == LeveeErrors.Internal)
        {
            throw new ArgumentException(TestingChecks.RefusalInternal.Format(), nameof(code));
        }
        return Kinds.TryGetValue(code, out var kind)
            ? Error.Of(kind, code, message ?? $"{code}, as a test made it.")
            : throw new ArgumentException(TestingChecks.RefusalUnknown.Format(code), nameof(code));
    }

    /// <summary>
    /// What a caller is answered for a bug: <see cref="ErrorKind.Internal"/>, its <paramref name="trace"/> (a fresh one where none
    /// is given), transient unless the same call meets it every time (<paramref name="repeats"/>).
    /// </summary>
    public static Error Internal(string? trace = null, bool repeats = false) =>
        Error.Internal(trace ?? System.Diagnostics.ActivityTraceId.CreateRandom().ToHexString(), repeats);

    /// <summary><paramref name="error"/> thrown where no result carries it (a stream's end, a drain's delivery), as Levee throws one told from elsewhere.</summary>
    public static OperationFailedException Failed(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new OperationFailedException(error);
    }
}
