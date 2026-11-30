using Microsoft.AspNetCore.Http;

namespace Levee.Web;

/// <summary>What a fragment does with an operation's result as it renders: shows its value, refuses its form, or fails as an endpoint would.</summary>
public static class FragmentFailure
{
    /// <summary>
    /// <paramref name="result"/>'s value; a failure ends the render, answered as <see cref="LeveeResults.Failure(Error)"/>:
    /// to htmx the problem, which the layout's <c>&lt;levee-failure&gt;</c> shows (signed out, the page reloads), to a whole
    /// page its status alone. A form refused isn't a failure: it's <see cref="Refuse(HttpContext, Error)"/>'s.
    /// </summary>
    public static T OrFail<T>(this Result<T> result) =>
        result.IsSuccess ? result.Value : throw new FragmentFailedException(result.Error!);

    /// <summary>
    /// As the other overload, awaiting the send: a <see cref="Fragment{TData}"/>'s load made of several,
    /// <c>var notes = await Platform.SendAsync(new ListNotes(Tenant), ct).OrFail();</c>.
    /// </summary>
    public static async Task<T> OrFail<T>(this Task<Result<T>> result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return (await result.ConfigureAwait(false)).OrFail();
    }

    /// <summary>
    /// The form a post fragment answers, refused by <paramref name="error"/>: the response is 422, which htmx swaps where the
    /// form is, and what this returns is what the form shows again, each error by its field. Only a validation failure
    /// (<see cref="ErrorKind.Validation"/>) refuses a form; any other fails the render as <see cref="OrFail{T}(Result{T})"/> does.
    /// </summary>
    public static FormRefusal Refuse(this HttpContext http, Error error)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(error);
        if (error.Kind != ErrorKind.Validation)
        {
            throw new FragmentFailedException(error);
        }
        http.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        return new FormRefusal(error);
    }

    /// <summary>As the other overload, for the web's own check of a field (<c>Http.Refuse("text", "Write something first.")</c>).</summary>
    public static FormRefusal Refuse(this HttpContext http, string field, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return http.Refuse(Error.Validation(LeveeErrors.InvalidInput, message,
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { [field] = [message] }));
    }
}

/// <summary>
/// Why a form was refused, for the form rendered again: <see cref="For"/> a field's error, beside it
/// (<c>aria-invalid="@(Refused?.For("text") is null ? "false" : "true")"</c>), and <see cref="Message"/> what the refusal says
/// of the whole.
/// </summary>
public sealed class FormRefusal
{
    private readonly Error _error;

    internal FormRefusal(Error error) => _error = error;

    /// <summary>What the refusal says, whichever field it names.</summary>
    public string Message => _error.Message;

    /// <summary>The fields it names, as it names them: a form's field names, or its operation's members, camelCase.</summary>
    public IReadOnlyCollection<string> Fields => (IReadOnlyCollection<string>?)_error.Fields?.Keys ?? [];

    /// <summary>
    /// <paramref name="field"/>'s errors, joined, matched whatever its case (the form's <c>text</c> is the operation's
    /// <c>Text</c>) and however the platform names it: as its handler does, or as the path its input was read at
    /// (<c>$.text</c>); null when the refusal names it not.
    /// </summary>
    public string? For(string field)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (_error.Fields is null)
        {
            return null;
        }
        var said = _error.Fields.Where(f => string.Equals(FieldOf(f.Key), field, StringComparison.OrdinalIgnoreCase)).SelectMany(f => f.Value).ToList();
        return said.Count == 0 ? null : string.Join(" ", said);
    }

    // Input the platform couldn't read names its member as System.Text.Json's path does.
    private static string FieldOf(string key) => key.StartsWith("$.", StringComparison.Ordinal) ? key[2..] : key;
}

/// <summary>A render ended by an operation's failure, which <c>MapLeveeWeb</c> answers as <see cref="LeveeResults.Failure(Error)"/>.</summary>
internal sealed class FragmentFailedException(Error error) : Exception($"{error.Code}: {error.Message}")
{
    public Error Error { get; } = error;
}
