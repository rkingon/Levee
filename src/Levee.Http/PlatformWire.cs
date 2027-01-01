using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace Levee.Http;

/// <summary>What another Levee platform sends, read as the contract's wire: a result or a subscription's item, and a failure.</summary>
internal static class PlatformWire
{
    public static ContractNulls NullsOf<T>(string? written) =>
        written is null ? ContractNulls.Of(typeof(T), Nullable.GetUnderlyingType(typeof(T)) is not null) : ContractNulls.Parse(written);

    /// <summary>
    /// <paramref name="body"/> as the contract's <typeparamref name="T"/>, a null held to where <paramref name="nulls"/> takes
    /// one. What refused it may quote it, so only the type and the failure's are told, as of any provider's body.
    /// </summary>
    [SuppressMessage("Design", "CA1031", Justification = "Whatever reading a platform's body throws is the body refused, never text to repeat.")]
    public static Result<T> Read<T>(ProviderCall call, byte[] body, ContractNulls nulls, Func<string, Error> unexpected)
    {
        T? value;
        try
        {
            using var wire = JsonDocument.Parse(body);
            value = wire.RootElement.Deserialize<T>(call.Provider.Wire);
            if (ContractNulls.Find(wire.RootElement, typeof(T), nulls) is not null)
            {
                return unexpected($"its body holds a null where its contract's {typeof(T).Name} takes none");
            }
        }
        catch (Exception e)
        {
            call.Unread(typeof(T), e);
            return unexpected($"its body isn't its contract's {typeof(T).Name}");
        }
        return Result<T>.Success(value!);
    }

    /// <summary><paramref name="problem"/> as the failure <paramref name="call"/>'s platform said, marked as its own; one that disagrees with itself is <paramref name="unexpected"/>'s.</summary>
    public static Error Said(ProviderCall call, ProblemView problem, int status, TimeSpan? retryAfter, Func<string, Error> unexpected)
    {
        Error? unread = null;
        var said = ContractWire.ReadProblem(problem, status, retryAfter, why => unread = unexpected(why));
        return unread ?? said with { SaidBy = $"{call.Provider.Name} {call.Action.Name}" };
    }

    /// <summary>The problem a platform answered, or null where <paramref name="body"/> isn't one.</summary>
    public static ProblemView? Problem(byte[] body)
    {
        try
        {
            return JsonSerializer.Deserialize<ProblemView>(body, LeveeJson.Answers);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
