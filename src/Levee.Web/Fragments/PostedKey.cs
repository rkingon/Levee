using Levee.Client;
using Microsoft.AspNetCore.Http;

namespace Levee.Web;

/// <summary>
/// The idempotency key an <see cref="HxForm"/> carries: posted with its fields, the key its post fragment's write is sent
/// under (<see cref="FormKey"/>), and kept by the form answered refused, so a form sent again after its answer was lost
/// repeats it and gets the first answer.
/// </summary>
internal static class PostedKey
{
    public const string Field = "idempotency-key";

    private static readonly object Item = new();

    /// <summary>
    /// The key <paramref name="http"/>'s post carried, as it was sent (empty when sent empty, twice or too long, which the client
    /// refuses rather than write under a fresh one); null when it carried none, a form from before forms had one. One the
    /// client sends is kept on the request, with the fragment it was posted to and its route's values, for the form that answers it.
    /// </summary>
    public static async Task<string?> ReadAsync(HttpContext http, Type fragment, IReadOnlyDictionary<string, object?> route)
    {
        if (!HttpMethods.IsPost(http.Request.Method) || !http.Request.HasFormContentType)
        {
            return null;
        }
        var form = await http.Request.ReadFormAsync(http.RequestAborted);
        if (!form.TryGetValue(Field, out var sent))
        {
            return null;
        }
        // Room left for the numbered keys of an operation sent again in the post (key/2), each still one the client sends.
        var key = sent is [{ Length: <= 240 } one] ? one : "";
        if (FormKey.IsKey(key))
        {
            http.Items[Item] = new Posted(key, fragment, route);
        }
        return key;
    }

    /// <summary>
    /// The key a form posting to <paramref name="post"/> renders with: the one it posted, when this is its own post answered
    /// refused; a fresh one otherwise, so a form answered done, or another form in the answer, is a new request.
    /// </summary>
    public static string For(HttpContext? http, FragmentUrl post)
    {
        if (http is { Response.StatusCode: StatusCodes.Status422UnprocessableEntity } && http.Items.TryGetValue(Item, out var item) && item is Posted posted
            && posted.Fragment == post.Component && post.Values.All(v => posted.Route.TryGetValue(v.Key, out var bound) && Equals(bound, v.Value)))
        {
            // One form keeps it: a second posting to the same place in the answer is another request, whose key mustn't answer this one's.
            http.Items.Remove(Item);
            return posted.Key;
        }
        return Guid.CreateVersion7((http?.RequestServices.GetService(typeof(TimeProvider)) as TimeProvider ?? TimeProvider.System).GetUtcNow()).ToString();
    }

    private sealed record Posted(string Key, Type Fragment, IReadOnlyDictionary<string, object?> Route);
}
