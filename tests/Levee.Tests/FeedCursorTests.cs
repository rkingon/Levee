using System.Text.Json;

namespace Levee.Tests;

public sealed record PageOfNotes(List<string> Notes, FeedCursor Next, FeedCursor? After);

/// <summary>A feed's cursor on the contract wire: opaque text a client hands back unchanged.</summary>
public sealed class FeedCursorTests
{
    [Fact]
    public void A_cursor_is_written_as_text_and_read_back_as_written()
    {
        var cursor = new FeedCursor(4_294_967_302, "3f2c:with a colon");

        var written = JsonSerializer.Serialize(new PageOfNotes(["a"], cursor, FeedCursor.Start), LeveeJson.Options);
        var read = JsonSerializer.Deserialize<PageOfNotes>(written, LeveeJson.Options)!;

        Assert.Equal(cursor, read.Next);
        Assert.Equal((4_294_967_302UL, "3f2c:with a colon"), (read.Next.Transaction, read.Next.Key));
        Assert.Equal(FeedCursor.Start, read.After);
        Assert.Contains("\"after\":\"\"", written, StringComparison.Ordinal);
        Assert.Matches(FeedCursor.Format, cursor.ToString());
    }

    /// <summary>A cursor at now carries the snapshot it was made in, written short, and every form reads back as it was written.</summary>
    [Fact]
    public void Every_form_of_a_cursor_reads_back_as_written_and_a_snapshot_is_written_as_gaps()
    {
        FeedCursor[] cursors =
        [
            new(42, null),
            new(42, "with ; and : and ."),
            new(4_294_967_302, null, 4_294_967_310, [4_294_967_302, 4_294_967_303, 4_294_967_309]),
            new(4_294_967_303, "a key", 4_294_967_310, [4_294_967_303, 4_294_967_309]),
        ];

        foreach (var cursor in cursors)
        {
            Assert.True(FeedCursor.TryParse(cursor.ToString(), out var read));
            Assert.Equal(cursor, read);
            Assert.Equal(cursor.GetHashCode(), read.GetHashCode());
            Assert.Matches(FeedCursor.Format, cursor.ToString());
        }
        Assert.Equal("4294967310.1.6.1;4294967302", System.Text.Encoding.UTF8.GetString(System.Buffers.Text.Base64Url.DecodeFromChars(cursors[2].ToString())));
        Assert.NotEqual(cursors[2], new FeedCursor(4_294_967_302, null, 4_294_967_310, [4_294_967_302, 4_294_967_309]));
    }

    [Theory]
    [InlineData("0")]                   // Start is written empty
    [InlineData("0:key")]
    [InlineData("10.0;5")]             // a running transaction at the snapshot's end
    [InlineData("10.4.7;5")]           // below transaction 0
    [InlineData("0.1;5")]
    [InlineData("10.x;5")]
    public void A_cursor_no_page_writes_is_refused(string text)
    {
        Assert.False(FeedCursor.TryParse(System.Buffers.Text.Base64Url.EncodeToString(System.Text.Encoding.UTF8.GetBytes(text)), out _));
    }

    [Theory]
    [InlineData("\"not base64url!\"")]
    [InlineData("\"bm8tY29sb24\"")] // no-colon
    [InlineData("\"eDox\"")] // x:1
    [InlineData("12")]
    public void What_no_page_handed_out_is_refused_as_the_callers_input(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<FeedCursor>(json, LeveeJson.Options));
    }

    [Fact]
    public void A_contract_may_carry_a_cursor()
    {
        Assert.Null(OperationCatalog.Unreadable(typeof(PageOfNotes)));
        Assert.Equal("string", LeveeJson.Schema(typeof(FeedCursor))["type"]?.GetValue<string>());
    }
}
