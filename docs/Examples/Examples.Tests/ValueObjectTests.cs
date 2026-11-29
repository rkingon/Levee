using System.Text.Json;
using Examples.Contracts;
using Examples.Kernel;
using Levee;

namespace Examples.Tests;

public sealed class ValueObjectTests
{
    // begin-snippet: value-object-test
    [Theory]
    [InlineData("abc-123456")]
    [InlineData("ABC123456")]
    [InlineData("ABC-12345")]
    [InlineData(" ABC-123456")]
    public void A_serial_number_that_doesnt_match_its_pattern_is_refused_on_the_wire(string serial)
    {
        var sent = $$"""{ "tenant": "acme", "serial": "{{serial}}" }""";

        var refused = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<FindDevice>(sent, LeveeJson.Options));

        Assert.Equal("$.serial", refused.Path);
    }
    // end-snippet

    [Fact]
    public void A_serial_number_that_matches_is_read_and_written_as_the_string_it_is()
    {
        var read = JsonSerializer.Deserialize<FindDevice>("""{ "tenant": "acme", "serial": "ABC-123456" }""", LeveeJson.Options)!;

        Assert.Equal("ABC-123456", read.Serial.Value);
        Assert.Equal("""{"tenant":"acme","serial":"ABC-123456"}""", JsonSerializer.Serialize(read, LeveeJson.Options));
    }

    [Fact]
    public void A_serial_number_sent_as_anything_but_a_string_is_refused_before_its_converter_sees_it()
    {
        var refused = Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<FindDevice>("""{ "tenant": "acme", "serial": 123456 }""", LeveeJson.Options));

        Assert.Equal("$.serial", refused.Path);
    }

    [Fact]
    public void An_email_address_is_read_as_one_or_refused()
    {
        Assert.True(EmailAddress.TryParse(" Ada@Example.com ", out var ada));
        Assert.Equal("ada@example.com", ada.Value);
        Assert.False(EmailAddress.TryParse("ada.example.com", out _));
        Assert.False(EmailAddress.TryParse("ada@", out _));
        Assert.False(EmailAddress.TryParse("@example.com", out _));
        Assert.False(EmailAddress.TryParse("a@b@example.com", out _));
        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<DeviceView>("""{ "serial": "ABC-123456", "owner": "nobody" }""", LeveeJson.Options));
    }
}
