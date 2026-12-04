using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Levee;

/// <summary>
/// Where a reader of a feed is: past every row it was handed. Opaque: a client keeps the text it was handed and sends it
/// back, and never reads it. <see cref="Start"/> (the default) is before every row.
/// </summary>
[JsonConverter(typeof(FeedCursorJson))]
[ValueObject(typeof(string), Pattern = Format)]
[Brief("Everything since a client last asked (a sync, an export, a partner's poll), none of it missed, even a row whose transaction commits late",
    Shape = "The table's entity HasFeed() in the model and EnableFeed(table, key) in its migration; the read is the entity's set with its Where filters, AfterAsync(cursor, take, ct), answering a FeedPage<T> whose Next the contract carries back to the client as a FeedCursor. Never \"where id > last\" or \"where created_at > last\": a row whose transaction took a lower id or an earlier time and committed later is behind the cursor for good.",
    Index = "`HasFeed()` on the entity, `query.AfterAsync(cursor, take, ct)`",
    Doc = "docs/postgres.md#A feed")]
public readonly record struct FeedCursor
{
    internal const string Format = "^[A-Za-z0-9_-]*$";

    internal FeedCursor(ulong transaction, string key)
    {
        Transaction = transaction;
        Key = key;
    }

    /// <summary>Before every row: a reader's first page.</summary>
    public static FeedCursor Start => default;

    /// <summary>The transaction that inserted the last row handed; 0 at <see cref="Start"/>.</summary>
    internal ulong Transaction { get; }

    /// <summary>The last row's key as text, or null at <see cref="Start"/>.</summary>
    internal string? Key { get; }

    public override string ToString() =>
        Key is null ? "" : Base64Url.EncodeToString(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{Transaction}:{Key}")));

    /// <summary>The cursor <paramref name="text"/> is, as <see cref="ToString"/> wrote it; empty is <see cref="Start"/>.</summary>
    public static bool TryParse(string? text, out FeedCursor cursor)
    {
        cursor = default;
        if (text is null)
        {
            return false;
        }
        if (text.Length == 0)
        {
            return true;
        }
        string read;
        try
        {
            read = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(Base64Url.DecodeFromChars(text));
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            return false;
        }
        var colon = read.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || !ulong.TryParse(read.AsSpan(0, colon), NumberStyles.None, CultureInfo.InvariantCulture, out var transaction))
        {
            return false;
        }
        cursor = new FeedCursor(transaction, read[(colon + 1)..]);
        return true;
    }
}

/// <summary>A page of a feed: its rows, in the feed's order, and the cursor after the last of them (the one handed in when there are none).</summary>
public sealed record FeedPage<T>(IReadOnlyList<T> Rows, FeedCursor Next);

internal sealed class FeedCursorJson : JsonConverter<FeedCursor>
{
    public override FeedCursor Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        FeedCursor.TryParse(reader.GetString(), out var cursor)
            ? cursor
            : throw new JsonException("A feed cursor is the text a page handed back, unchanged; empty for the first page.");

    public override void Write(Utf8JsonWriter writer, FeedCursor value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
}
