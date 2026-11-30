namespace Levee.Web;

/// <summary>What a fragment does with an operation's result as it renders: shows its value, or fails as an endpoint would.</summary>
public static class FragmentFailure
{
    /// <summary>
    /// <paramref name="result"/>'s value; a failure ends the render, answered as <see cref="LeveeResults.Failure(Error)"/>:
    /// to htmx the problem, which the layout's <c>&lt;levee-failure&gt;</c> shows (signed out, the page reloads), to a whole
    /// page its status alone. A form refused isn't a failure: it's rendered again, its error by its field, answered 422.
    /// </summary>
    public static T OrFail<T>(this Result<T> result) =>
        result.IsSuccess ? result.Value : throw new FragmentFailedException(result.Error!);

    /// <summary>As the other overload, awaiting the send: <c>_notes = await Platform.SendAsync(new ListNotes(Tenant), ct).OrFail();</c>.</summary>
    public static async Task<T> OrFail<T>(this Task<Result<T>> result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return (await result.ConfigureAwait(false)).OrFail();
    }
}

/// <summary>A render ended by an operation's failure, which <c>MapLeveeWeb</c> answers as <see cref="LeveeResults.Failure(Error)"/>.</summary>
internal sealed class FragmentFailedException(Error error) : Exception($"{error.Code}: {error.Message}")
{
    public Error Error { get; } = error;
}
