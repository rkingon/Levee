using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Levee.Tests;

/// <summary>What a <see cref="QuotaBy.Member"/> quota counts: one text per value, however its converter spells it, and never the value in a failure.</summary>
public sealed class QuotaDigestTests
{
    private static readonly DigestBoard Board = new("ada@example.com", new LoudGuid(Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e")), new SignedZero(0),
        new WideInt(1), new Loud("ada@example.com"), 7L, new Halted("ada@example.com"));

    private static byte[]? Digest(string member, IOperation operation) =>
        Quotas.Digest(OperationDescriptor.Create<DigestBoard, BoardView>("probe.digest", "", "member", Effects.Write, Idempotency.Idempotent, false,
            metadata: [new QuotaAttribute("digests") { By = QuotaBy.Member, Member = member, Limit = 1, WindowSeconds = 60 }]), operation);

    private static byte[] Sha(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));

    [Theory]
    [InlineData(nameof(DigestBoard.Address), "ada@example.com")]
    [InlineData(nameof(DigestBoard.Id), "0f8fad5b-d9cb-469f-a165-70867728950e")]
    [InlineData(nameof(DigestBoard.Zero), "0")]
    [InlineData(nameof(DigestBoard.Seat), "7")]
    public void A_value_is_counted_as_one_text_however_its_converter_spells_it(string member, string text) =>
        Assert.Equal(Sha(text), Digest(member, Board));

    [Fact]
    public void A_member_with_a_default_left_out_is_counted_as_its_default()
    {
        var descriptor = OperationDescriptor.Create<RegionBoard, BoardView>("probe.region", "", "member", Effects.Write, Idempotency.Idempotent, false,
            metadata: [new QuotaAttribute("regions") { By = QuotaBy.Member, Member = nameof(RegionBoard.Region), Limit = 1, WindowSeconds = 60 }]);

        Assert.Equal(Quotas.Digest(descriptor, JsonSerializer.Deserialize<RegionBoard>("{}", LeveeJson.Options)!),
            Quotas.Digest(descriptor, JsonSerializer.Deserialize<RegionBoard>("""{"region":0}""", LeveeJson.Options)!));
    }

    [Fact]
    public void A_converter_that_writes_past_its_declared_scalar_or_throws_fails_naming_its_type_never_its_value()
    {
        var wide = Assert.Throws<InvalidOperationException>(() => Digest(nameof(DigestBoard.Wide), Board));
        var loud = Assert.Throws<InvalidOperationException>(() => Digest(nameof(DigestBoard.Loud), Board));
        var cancelled = Assert.Throws<InvalidOperationException>(() => Digest(nameof(DigestBoard.Cancelled), Board));

        Assert.StartsWith("probe.digest's quota counts by a WideInt, which declares it's written as a Int32, but its converter wrote a Number", wide.Message,
            StringComparison.Ordinal);
        Assert.Contains("but its converter wrote nothing, throwing JsonException", loud.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("ada@", loud.Message, StringComparison.Ordinal);
        Assert.Null(loud.InnerException);
        Assert.DoesNotContain("ada@", cancelled.Message, StringComparison.Ordinal);
        Assert.Null(cancelled.InnerException);
    }
}

[Operation("probe.digest_board", "member", CallerScoped = true)]
public sealed record DigestBoard(string Address, LoudGuid Id, SignedZero Zero, WideInt Wide, Loud Loud, long Seat, Halted Cancelled) : IOperation<BoardView>;

[Operation("probe.region_board", "member", CallerScoped = true)]
public sealed record RegionBoard(int Region = 0) : IOperation<BoardView>;

internal sealed class DigestBoardHandler : IOperationHandler<DigestBoard, BoardView>
{
    public Task<Result<BoardView>> HandleAsync(DigestBoard operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<BoardView>>(new BoardView(operation.Address, 1, context.Principal.Subject));
}

internal sealed class RegionBoardHandler : IOperationHandler<RegionBoard, BoardView>
{
    public Task<Result<BoardView>> HandleAsync(RegionBoard operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<BoardView>>(new BoardView("region", operation.Region, context.Principal.Subject));
}

/// <summary>A Guid its converter writes upper case.</summary>
[JsonConverter(typeof(LoudGuidJson))]
[ValueObject(typeof(Guid))]
public sealed record LoudGuid(Guid Value);

public sealed class LoudGuidJson : JsonConverter<LoudGuid>
{
    public override LoudGuid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetGuid());

    public override void Write(Utf8JsonWriter writer, LoudGuid value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value.ToString("D").ToUpperInvariant());
}

/// <summary>Zero its converter writes as <c>-0</c>.</summary>
[JsonConverter(typeof(SignedZeroJson))]
[ValueObject(typeof(int))]
public sealed record SignedZero(int Value);

public sealed class SignedZeroJson : JsonConverter<SignedZero>
{
    public override SignedZero Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetInt32());

    public override void Write(Utf8JsonWriter writer, SignedZero value, JsonSerializerOptions options) => writer.WriteRawValue(value.Value == 0 ? "-0" : $"{value.Value}");
}

/// <summary>Declared an int, written past one.</summary>
[JsonConverter(typeof(WideIntJson))]
[ValueObject(typeof(int))]
public sealed record WideInt(int Value);

public sealed class WideIntJson : JsonConverter<WideInt>
{
    public override WideInt Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetInt32());

    public override void Write(Utf8JsonWriter writer, WideInt value, JsonSerializerOptions options) => writer.WriteNumberValue(int.MaxValue + 1L);
}

/// <summary>A converter whose failure says the value it was handed.</summary>
[JsonConverter(typeof(LoudJson))]
[ValueObject(typeof(string))]
public sealed record Loud(string Value);

public sealed class LoudJson : JsonConverter<Loud>
{
    public override Loud Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetString()!);

    public override void Write(Utf8JsonWriter writer, Loud value, JsonSerializerOptions options) => throw new JsonException($"Can't write {value.Value}.");
}

/// <summary>A converter whose failure says the value, as a cancellation.</summary>
[JsonConverter(typeof(HaltedJson))]
[ValueObject(typeof(string))]
public sealed record Halted(string Value);

public sealed class HaltedJson : JsonConverter<Halted>
{
    public override Halted Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetString()!);

    public override void Write(Utf8JsonWriter writer, Halted value, JsonSerializerOptions options) => throw new OperationCanceledException($"Halted at {value.Value}.");
}
