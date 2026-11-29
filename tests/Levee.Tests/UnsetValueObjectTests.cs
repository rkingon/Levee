using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>A struct value object over a string: its default holds no string, and its converter writes that as null.</summary>
[JsonConverter(typeof(SerialJson))]
[ValueObject(typeof(string), Pattern = "^[A-Z]{3}$")]
public readonly record struct Serial(string Value);

public sealed class SerialJson : JsonConverter<Serial>
{
    public override Serial Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetString()!);

    public override void Write(Utf8JsonWriter writer, Serial value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
}

/// <summary>A struct value object whose default is a value of its own: no copies, written as 0.</summary>
[JsonConverter(typeof(CopiesJson))]
[ValueObject(typeof(int))]
public readonly record struct Copies(int Value);

public sealed class CopiesJson : JsonConverter<Copies>
{
    public override Copies Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetInt32());

    public override void Write(Utf8JsonWriter writer, Copies value, JsonSerializerOptions options) => writer.WriteNumberValue(value.Value);
}

/// <summary>A struct value object whose converter fails on the default it was never written for.</summary>
[JsonConverter(typeof(ShoutJson))]
[ValueObject(typeof(string))]
public readonly record struct Shout(string Value);

public sealed class ShoutJson : JsonConverter<Shout>
{
    public override Shout Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetString()!);

    public override void Write(Utf8JsonWriter writer, Shout value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value.ToUpperInvariant());
}

public sealed record SerialLabel(Serial Serial, Serial? Spare = null, Copies Copies = default);

public sealed record Shouted(Shout Shout);

public sealed record SerialView(Serial Serial);

[Operation("probe.serial", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record EchoSerial(Serial Serial, bool Unset = false) : IOperation<SerialView>;

internal sealed class EchoSerialHandler : IOperationHandler<EchoSerial, SerialView>
{
    public Task<Result<SerialView>> HandleAsync(EchoSerial operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<SerialView>>(new SerialView(operation.Unset ? default : operation.Serial));
}

public sealed class UnsetValueObjectTests
{
    private static readonly Member Admin = new("ada", "acme", Admin: true);

    [Fact]
    public void A_default_value_object_written_as_null_is_refused_with_the_fix()
    {
        var refused = Assert.Throws<UnsetValueObjectException>(() => JsonSerializer.Serialize(new SerialLabel(default), LeveeJson.Options));

        Assert.Equal(ContractChecks.UnsetValueObject.Format("Serial", "null", "String"), refused.Message);
    }

    [Fact]
    public void A_default_value_object_whose_converter_fails_on_it_is_refused_with_the_fix()
    {
        var refused = Assert.Throws<UnsetValueObjectException>(() => JsonSerializer.Serialize(new Shouted(default), LeveeJson.Options));

        Assert.Equal(ContractChecks.UnsetValueObject.Format("Shout", "NullReferenceException", "String"), refused.Message);
        Assert.IsType<NullReferenceException>(refused.InnerException);
    }

    [Fact]
    public void A_dictionary_keyed_by_a_default_value_object_is_refused()
    {
        Assert.Throws<UnsetValueObjectException>(() =>
            JsonSerializer.Serialize(new Dictionary<Shout, int> { [default] = 1 }, LeveeJson.Options));
    }

    [Fact]
    public void A_made_value_a_null_left_null_and_a_default_written_as_its_scalar_are_written_as_they_are()
    {
        Assert.Equal("""{"serial":"ABC","spare":null,"copies":0}""", JsonSerializer.Serialize(new SerialLabel(new Serial("ABC")), LeveeJson.Options));
        Assert.Equal("""{"shout":"HEY"}""", JsonSerializer.Serialize(new Shouted(new Shout("hey")), LeveeJson.Options));
    }

    [Theory]
    [InlineData("""{"serial":null}""")]
    [InlineData("""{}""")]
    public void A_value_object_read_as_null_or_left_out_where_it_takes_none_is_refused(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SerialLabel>(json, LeveeJson.Options));
    }

    [Fact]
    public async Task An_input_sent_typed_with_a_default_value_object_is_internal_and_runs_nothing()
    {
        var store = new Store();
        var dispatcher = DispatcherTests.Services(store, new Outcomes()).GetRequiredService<Dispatcher>();

        var result = await dispatcher.SendAsync(new EchoSerial(default), Admin, CancellationToken.None);

        Assert.Equal((ErrorKind.Internal, LeveeErrors.Internal), (result.Error!.Kind, result.Error.Code));
        Assert.Empty(store.Begun);
    }

    [Fact]
    public async Task A_result_carrying_a_default_value_object_is_internal_and_rolls_the_write_back()
    {
        var store = new Store();
        var dispatcher = DispatcherTests.Services(store, new Outcomes()).GetRequiredService<Dispatcher>();

        var result = await dispatcher.SendAsync(new EchoSerial(new Serial("ABC"), Unset: true), Admin, CancellationToken.None);

        Assert.Equal((ErrorKind.Internal, LeveeErrors.Internal), (result.Error!.Kind, result.Error.Code));
        Assert.Equal(0, store.Commits);
    }

    [Fact]
    public async Task A_made_value_object_runs_and_commits()
    {
        var store = new Store();
        var dispatcher = DispatcherTests.Services(store, new Outcomes()).GetRequiredService<Dispatcher>();

        var result = await dispatcher.SendAsync(new EchoSerial(new Serial("ABC")), Admin, CancellationToken.None);

        Assert.Equal("ABC", result.Value.Serial.Value);
        Assert.Equal(1, store.Commits);
    }
}
