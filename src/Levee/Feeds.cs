using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Levee;

/// <summary>
/// Where a reader of a feed is: past every row it was handed, or past exactly what was committed as the set's
/// <c>NowAsync</c> was asked. Opaque: a client keeps the text it was handed and sends it back, and never reads it.
/// <see cref="Start"/> (the default) is before every row.
/// </summary>
[JsonConverter(typeof(FeedCursorJson))]
[ValueObject(typeof(string), Pattern = Format)]
[Brief("Everything since a client last asked (a sync, a partner's poll), none missed, even a row committed late",
    Shape = "The entity HasFeed() in the model, EnableFeed(table, key) in its migration; the read: the entity's set, filtered, AfterAsync(cursor, take, ct), answering a FeedPage<T> whose Next the contract carries back as a FeedCursor, and whose Pending says rows are held back to ask for soon; a reader that wants only what comes next starts at the entity's set's NowAsync(ct). Never \"where id > last\" or \"where created_at > last\".",
    Index = "`HasFeed()` on the entity, `query.AfterAsync(cursor, take, ct)`, `db.Notes.NowAsync(ct)`",
    Doc = "docs/postgres.md#A feed")]
public readonly record struct FeedCursor
{
    internal const string Format = "^[A-Za-z0-9_-]*$";

    internal FeedCursor(ulong transaction, string? key, ulong until = 0, ulong[]? running = null)
    {
        Transaction = transaction;
        Key = key;
        Until = until;
        _running = until == 0 ? null : running ?? [];
    }

    /// <summary>Before every row: a reader's first page.</summary>
    public static FeedCursor Start => default;

    /// <summary>The transaction that inserted the last row handed; with no <see cref="Key"/>, the first transaction any of whose rows is still to come.</summary>
    internal ulong Transaction { get; }

    /// <summary>The last row's key as text; null for every row of <see cref="Transaction"/> still to come, since no key of every key type is below all others.</summary>
    internal string? Key { get; }

    /// <summary>
    /// With <see cref="Running"/>, the snapshot a cursor made at now was made in: below it, only the rows of a transaction then
    /// running are still to come; 0 for none.
    /// </summary>
    internal ulong Until { get; }

    private readonly ulong[]? _running;

    /// <summary>The transactions below <see cref="Until"/> still running as the cursor was made, ascending.</summary>
    internal IReadOnlyList<ulong> Running => _running ?? [];

    public bool Equals(FeedCursor other) =>
        Transaction == other.Transaction && Key == other.Key && Until == other.Until && Running.SequenceEqual(other.Running);

    public override int GetHashCode() => HashCode.Combine(Transaction, Key, Until, Running.Count);

    public override string ToString()
    {
        if (Key is null && Transaction == 0 && Until == 0)
        {
            return "";
        }
        var text = new StringBuilder();
        if (Until != 0)
        {
            // Each running transaction as its distance below the next one up (the last below Until), so the busy snapshot of
            // writers that began together stays a digit or two apiece.
            text.Append(CultureInfo.InvariantCulture, $"{Until}");
            for (var i = Running.Count - 1; i >= 0; i--)
            {
                text.Append(CultureInfo.InvariantCulture, $".{(i == Running.Count - 1 ? Until : Running[i + 1]) - Running[i]}");
            }
            text.Append(';');
        }
        text.Append(CultureInfo.InvariantCulture, $"{Transaction}");
        if (Key is not null)
        {
            text.Append(':').Append(Key);
        }
        return Base64Url.EncodeToString(Encoding.UTF8.GetBytes(text.ToString()));
    }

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
        // A key's text may hold any character, so the snapshot is looked for only before the key's colon.
        var colon = read.IndexOf(':', StringComparison.Ordinal);
        var head = colon < 0 ? read : read[..colon];
        var semicolon = head.IndexOf(';', StringComparison.Ordinal);
        ulong until = 0;
        ulong[]? running = null;
        if (semicolon >= 0)
        {
            var parts = head[..semicolon].Split('.');
            if (!Number(parts[0], out until) || until == 0)
            {
                return false;
            }
            running = new ulong[parts.Length - 1];
            var above = until;
            for (var i = 1; i < parts.Length; i++)
            {
                if (!Number(parts[i], out var below) || below == 0 || below >= above)
                {
                    return false;
                }
                above -= below;
                running[^i] = above;
            }
        }
        if (!Number(head[(semicolon + 1)..], out var transaction))
        {
            return false;
        }
        var key = colon < 0 ? null : read[(colon + 1)..];
        if (transaction == 0 && (key is not null || until == 0))
        {
            return false;
        }
        cursor = new FeedCursor(transaction, key, until, running);
        return true;
    }

    private static bool Number(string text, out ulong value) =>
        ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
}

/// <summary>
/// A page of a feed: its rows, in the feed's order; the cursor after the last of them (the one handed in when there are
/// none); and whether rows the query keeps are committed past it but held back behind an older transaction still running,
/// so a reader at the end asks again soon. A row a running transaction writes is unseen until it commits: false says only
/// that nothing committed is waiting.
/// </summary>
public sealed record FeedPage<T>(IReadOnlyList<T> Rows, FeedCursor Next, bool Pending);

internal sealed class FeedCursorJson : JsonConverter<FeedCursor>
{
    public override FeedCursor Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        FeedCursor.TryParse(reader.GetString(), out var cursor)
            ? cursor
            : throw new JsonException("A feed cursor is the text a page handed back, unchanged; empty for the first page.");

    public override void Write(Utf8JsonWriter writer, FeedCursor value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
}
