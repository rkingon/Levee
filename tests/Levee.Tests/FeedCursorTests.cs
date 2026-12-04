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
