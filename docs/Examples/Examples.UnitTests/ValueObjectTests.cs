using System.Text.Json;
using Examples.Contracts;
using Examples.Kernel;
using Levee;

namespace Examples.UnitTests;

public sealed class ValueObjectTests
{
    // begin-snippet: value-object-test
    [Theory]
    [InlineData("abc-123456")]
    [InlineData("ABC123456")]
    [InlineData("ABC-12345")]
    [InlineData(" ABC-123456")]
    [InlineData(@"ABC-123456\n")]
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

    [Theory]
    [InlineData("ada.example.com")]
    [InlineData("ada@")]
    [InlineData("@example.com")]
    [InlineData("a@b@example.com")]
    [InlineData("ada@bad domain")]
    [InlineData("ada@example")]
    [InlineData(" ada@example.com")]
    [InlineData("ada..lovelace@example.com")]
    [InlineData(@"ada@example.com\n")]
    public void An_address_the_email_format_doesnt_name_is_refused_on_the_wire(string owner)
    {
        var sent = $$"""{ "serial": "ABC-123456", "owner": "{{owner}}" }""";

        var refused = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DeviceView>(sent, LeveeJson.Options));

        Assert.Equal("$.owner", refused.Path);
    }

    [Fact]
    public void An_email_address_is_read_as_one_in_lower_case()
    {
        Assert.True(EmailAddress.TryParse("Ada.Lovelace+devices@Example.co.uk", out var ada));
        Assert.Equal("ada.lovelace+devices@example.co.uk", ada.Value);
    }

    [Fact]
    public void A_value_never_made_by_its_parse_isnt_written()
    {
        // Levee refuses a default on the wire, so the converters needn't guard against one.
        Assert.ThrowsAny<InvalidOperationException>(() => JsonSerializer.Serialize(new DeviceView(default, default), LeveeJson.Options));
    }
}
