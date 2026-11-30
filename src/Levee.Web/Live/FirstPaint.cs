using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Primitives;

namespace Levee.Web;

/// <summary>
/// What a live page's first paint showed: for each event a region follows (<c>Push="@NoteEvents.Changed"</c>), a digest of
/// the data its fragment loaded. Its <see cref="HxLive"/> sends it on the stream's URL, and the stream, once its
/// subscription follows, pushes a fragment again only when what it loads now isn't what the page showed: what committed
/// between the page's render and the stream's opening is shown, and nothing is sent when nothing did.
/// </summary>
internal sealed class FirstPaint(Action changed)
{
    /// <summary>The stream's query parameter, one <c>event:digest</c> for each event a region showed.</summary>
    public const string Key = "levee-seen";

    // Null where regions following one event showed different data, or one couldn't say: the stream pushes it.
    private readonly SortedDictionary<string, string?> _showed = new(StringComparer.Ordinal);

    public void Showed(SseEvent @event, string? digest)
    {
        var before = _showed.TryGetValue(@event.Name, out var held);
        var now = before && held != digest ? null : digest;
        if (before && held == now)
        {
            return;
        }
        _showed[@event.Name] = now;
        changed();
    }

    /// <summary><paramref name="stream"/> with what the page showed on it, and whom it showed it to (<see cref="LiveCaller"/>).</summary>
    public string Url(string stream, string? caller = null)
    {
        var showed = _showed.Where(s => s.Value is not null).Select(s => $"{Key}={Uri.EscapeDataString($"{s.Key}:{s.Value}")}")
            .Concat(caller is null ? [] : [$"{LiveCaller.Key}={caller}"]).ToList();
        return showed.Count == 0 ? stream : $"{stream}{(stream.Contains('?', StringComparison.Ordinal) ? '&' : '?')}{string.Join('&', showed)}";
    }

    /// <summary>What a stream's URL says its page showed, by event.</summary>
    public static Dictionary<string, string> Read(StringValues values)
    {
        var showed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var value in values)
        {
            var at = value?.LastIndexOf(':') ?? -1;
            if (at > 0 && at < value!.Length - 1)
            {
                showed[value[..at]] = value[(at + 1)..];
            }
        }
        return showed;
    }

    /// <summary>
    /// <paramref name="data"/> as the wire writes it, hashed: the same answer is the same digest, on the page and on its stream.
    /// Null for data the wire can't write, which the stream then pushes.
    /// </summary>
    public static string? Digest<TData>(TData data)
    {
        byte[] json;
        try
        {
            json = JsonSerializer.SerializeToUtf8Bytes(data, LeveeJson.Options);
        }
        catch (NotSupportedException)
        {
            return null;
        }
        return Base64Url.EncodeToString(SHA256.HashData(json).AsSpan(0, 16));
    }
}

/// <summary>
/// The load of the fragment a region shows, told once by the fragment as it loads (<see cref="Fragment{TData}"/>): a page's
/// region tells its <see cref="FirstPaint"/>, and a stream's render tells the stream what it would push.
/// </summary>
internal sealed class FragmentLoad(Type? fragment, Action<string?> loaded)
{
    private bool _told;

    public void Loaded<TData>(Type type, TData data)
    {
        // A fragment nested in the region's own isn't what the region shows.
        if (_told || type != fragment)
        {
            return;
        }
        _told = true;
        loaded(FirstPaint.Digest(data));
    }
}
