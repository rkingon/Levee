namespace Levee.Http;

/// <summary>What another Levee platform refuses with, put in the app's own words by the adapter that calls it.</summary>
public static class PlatformRefusals
{
    /// <summary>
    /// <paramref name="answer"/> with no code of the other platform's left in it, which no operation of the app's declares:
    /// each failure that platform said is what <paramref name="map"/> answers for it, and one it answers null for is
    /// <see cref="LeveeErrors.ProviderUnexpectedResponse"/>, naming the code. What the call itself failed with
    /// (<see cref="LeveeErrors.ProviderUnavailable"/>, <see cref="LeveeErrors.ProviderRateLimited"/>,
    /// <see cref="LeveeErrors.ProviderCredentialRefused"/>) is the app's already, and passes. A subscription's stream is held
    /// to it too, so it's mapped before its items are.
    /// </summary>
    /// <param name="answer">What an action of the platform's client answered.</param>
    /// <param name="map">The app's error for one of the platform's, or null for one it has none for; unset, it has none for any.</param>
    public static Result<T> MapRefusals<T>(this Result<T> answer, Func<Error, Error?>? map = null)
    {
        if (!answer.IsSuccess)
        {
            return Mapped(answer.Error, map);
        }
        if (answer.Value is IMapsRefusals stream)
        {
            stream.Map(e => Mapped(e, map));
        }
        return answer;
    }

    private static Error Mapped(Error error, Func<Error, Error?>? map) =>
        error.SaidBy is not { } platform ? error
        // Answered as it is, its code is one the app took for its own.
        : map?.Invoke(error) is { } own ? own with { SaidBy = null }
        : Error.Conflict(LeveeErrors.ProviderUnexpectedResponse, $"{platform} failed with {error.Code}, which its adapter doesn't map.");
}

/// <summary>An answer that may still fail as it's read, its failures mapped as they come.</summary>
internal interface IMapsRefusals
{
    void Map(Func<Error, Error> refusals);
}
