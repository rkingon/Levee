using System.Text.Json;
using System.Text.Json.Serialization;

namespace Levee.Tests;

public sealed class ClosedWireTests
{
    public readonly record struct Label(string Text);

    public sealed class LabelJson : JsonConverter<Label>
    {
        public override Label Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(JsonDocument.ParseValue(ref reader).RootElement.ToString());
        public override void Write(Utf8JsonWriter writer, Label value, JsonSerializerOptions options) => writer.WriteStringValue(value.Text);
    }

    public sealed class LabelFormatAttribute() : JsonConverterAttribute(typeof(LabelJson));

    public sealed record OnMember([property: JsonConverter(typeof(LabelJson))] Label Label);

    public sealed record OnDerived([property: LabelFormat] Label Label);

    [JsonConverter(typeof(UndeclaredJson))]
    public readonly record struct Undeclared(string Text);

    public sealed class UndeclaredJson : JsonConverter<Undeclared>
    {
        public override Undeclared Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetString()!);
        public override void Write(Utf8JsonWriter writer, Undeclared value, JsonSerializerOptions options) => writer.WriteStringValue(value.Text);
    }

    public sealed record OfUndeclared(Undeclared Value);

    [Fact]
    public void A_converter_is_a_value_objects_on_its_type_and_nowhere_else()
    {
        // Refused where the catalog is made: a converter on a member, or one on a type that doesn't say what it writes.
        foreach (var contract in new[] { typeof(OnMember), typeof(OnDerived), typeof(OfUndeclared) })
        {
            Assert.Throws<InvalidOperationException>(() => OperationCatalog.Prove([("review.label", contract)]));
        }
    }

    [ValueObject(typeof(int))]
    public readonly record struct Weight(int Grams);
    public sealed record Package(Weight? Weight);

    [Fact]
    public void Annotating_a_nullable_struct_without_a_converter_keeps_schema_and_value_together()
    {
        // Refused where the catalog is made: a [ValueObject] the serializer would write member by member promises a scalar it never sends.
        Assert.Throws<InvalidOperationException>(() => OperationCatalog.Prove([("review.package", typeof(Package))]));
    }

    public sealed record LegacyInvoice([property: JsonNumberHandling(JsonNumberHandling.WriteAsString)] int Number);

    [Fact]
    public void Accepted_member_number_handling_round_trips_its_own_output()
    {
        // Refused where the catalog is made: a JSON attribute on a member is outside the contract language.
        Assert.Contains("JSON attribute", Assert.Throws<InvalidOperationException>(() => OperationCatalog.Prove([("review.invoice", typeof(LegacyInvoice))])).Message, StringComparison.Ordinal);
    }

    public enum ParcelSize { Small, Large }

    [ValueObject(typeof(ParcelSize)), JsonConverter(typeof(SizeJson))]
    public readonly record struct Size(ParcelSize Value);

    public sealed class SizeJson : JsonConverter<Size>
    {
        public override Size Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            new(JsonSerializer.Deserialize<ParcelSize>(ref reader, options));
        public override void Write(Utf8JsonWriter writer, Size value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value.Value, options);
    }

    public sealed record Parcel(Size Size);

    [Fact]
    public void An_enum_behind_a_value_object_is_outside_the_language()
    {
        // The catalog shows an enum by its names; through a value object it would show them unchecked (an alias, a flag).
        var refused = Assert.Throws<InvalidOperationException>(() => OperationCatalog.Prove([("review.parcel", typeof(Parcel))])).Message;

        Assert.Contains("is a value object written as the enum ParcelSize", refused, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => JsonSerializer.SerializeToElement(new Size(ParcelSize.Small), LeveeJson.Options));
    }

    [Fact]
    public void A_member_left_off_the_wire_is_refused_on_a_contract()
    {
        Assert.Throws<InvalidOperationException>(() => OperationCatalog.Prove([("probe.unwritten", typeof(Unwritten))]));
    }

    public sealed record Unwritten(string Name)
    {
        [Secret, System.Text.Json.Serialization.JsonIgnore] public string? Kept { get; init; }
    }
}
