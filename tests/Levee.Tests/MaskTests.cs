using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Levee.Tests;

public sealed record Book(Dictionary<string, EmailAddress> ByName);

public sealed record Locker([property: JsonConverter(typeof(CredentialAsText))] Credential Key, string Label);

public sealed class CredentialAsText : JsonConverter<Credential>
{
    public override Credential Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetString()!);

    public override void Write(Utf8JsonWriter writer, Credential value, JsonSerializerOptions options) => writer.WriteStringValue(value.Token);
}

/// <summary>A vendor's profile its converter reads one field of, whatever else the vendor sends beside it.</summary>
[JsonConverter(typeof(ProfileByName))]
public sealed record Profile(string Name);

public sealed class ProfileByName : JsonConverter<Profile>
{
    public override Profile Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var read = JsonDocument.ParseValue(ref reader);
        return new(read.RootElement.GetProperty("name").GetString()!);
    }

    public override void Write(Utf8JsonWriter writer, Profile value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("name", value.Name);
        writer.WriteEndObject();
    }
}

public sealed record Customer(Profile Profile);

[JsonDerivedType(typeof(CardMethod), "card")]
[JsonDerivedType(typeof(BankMethod), "bank")]
public abstract record Method;

public sealed record CardMethod([property: Secret] string Token) : Method;

public sealed record BankMethod(string Bank) : Method;

public sealed record Wallet(Method Method);

/// <summary>
/// Bytes held to a record's contract (<see cref="LeveeJson.Mask"/>): each marked value replaced wherever the wire wrote it,
/// the whole of a value a converter writes, and nothing kept or shown whose marks its contract can't tell.
/// </summary>
public sealed class MaskTests
{
    private static LeveeJson.Masked Masked<T>(T value, bool personal = true) =>
        LeveeJson.Mask(JsonNode.Parse(JsonSerializer.Serialize(value, LeveeJson.Options)), typeof(T), LeveeJson.Options, personal, pruned: false);

    [Fact]
    public void A_value_a_converter_writes_whole_is_its_marker_as_the_whole_body()
    {
        var masked = Masked(new EmailAddress("ada@example.com"));

        Assert.Equal("\"[secret]\"", masked.Node!.ToJsonString());
    }

    [Fact]
    public void A_value_a_converter_writes_whole_is_its_marker_as_a_lists_element_and_a_dictionarys_value()
    {
        var mailing = Masked(new Mailing(new EmailAddress("ada@example.com"), [new EmailAddress("bob@example.com")])).Node!.ToJsonString();
        var book = Masked(new Book(new() { ["ada"] = new EmailAddress("ada@example.com") })).Node!.ToJsonString();

        Assert.DoesNotContain("@example.com", mailing, StringComparison.Ordinal);
        Assert.DoesNotContain("@example.com", book, StringComparison.Ordinal);
        Assert.Contains("\"ada\":\"[secret]\"", book, StringComparison.Ordinal);
    }

    [Fact]
    public void A_value_its_propertys_converter_writes_whole_is_its_marker()
    {
        var masked = Masked(new Locker(new Credential("token-mark"), "front door")).Node!.ToJsonString();

        Assert.DoesNotContain("token-mark", masked, StringComparison.Ordinal);
        Assert.Contains("front door", masked, StringComparison.Ordinal);
    }

    [Fact]
    public void A_personal_value_stays_where_only_secrets_are_masked()
    {
        var masked = Masked(new Contact("ada@example.com", "work"), personal: false);

        Assert.False(masked.Marked);
        Assert.Contains("ada@example.com", masked.Node!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void An_object_a_converter_reads_as_it_will_is_unaccounted_whatever_else_it_holds()
    {
        var masked = LeveeJson.Mask(JsonNode.Parse("""{"profile":{"name":"ada","address":"1 Main St"}}"""), typeof(Customer), LeveeJson.Options, personal: true, pruned: true);

        Assert.True(masked.Unaccounted);
    }

    [Fact]
    public void A_declared_type_a_derived_one_marks_stands_in_for_is_unaccounted()
    {
        Assert.True(Masked(new Wallet(new CardMethod("card-mark"))).Unaccounted);
        Assert.False(Masked(new Mailing(new EmailAddress("ada@example.com"), [])).Unaccounted);
    }
}
