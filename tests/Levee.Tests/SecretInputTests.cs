using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Levee.AspNetCore;
using Levee.Client;
using Levee.Generated;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>A tax id, as an app's Kernel declares one: written and read by its own converter.</summary>
[JsonConverter(typeof(TaxIdJson))]
[ValueObject(typeof(string), Pattern = Format)]
public readonly record struct TaxId
{
    public const string Format = "^[0-9]{3}-?[0-9]{2}-?[0-9]{4}$";

    private readonly string _digits;

    private TaxId(string digits) => _digits = digits;

    public static TaxId Parse(string text) =>
        System.Text.RegularExpressions.Regex.IsMatch(text, Format) ? new(text.Replace("-", "", StringComparison.Ordinal)) : throw new FormatException("Not a tax id.");

    public string Digits() => _digits;
}

internal sealed class TaxIdJson : JsonConverter<TaxId>
{
    public override TaxId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => TaxId.Parse(reader.GetString()!);

    public override void Write(Utf8JsonWriter writer, TaxId value, JsonSerializerOptions options) => writer.WriteStringValue(value.Digits());
}

public sealed record CreditFile(string Name, string LastFour);

[Operation("probe.pull_credit", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["probe.no_file"])]
public sealed record VerifyIdentity(string Tenant, string Name, [property: Secret] TaxId TaxId) : IOperation<CreditFile>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class VerifyIdentityHandler : IOperationHandler<VerifyIdentity, CreditFile>
{
    public static ConcurrentDictionary<string, string> Read { get; } = new(StringComparer.Ordinal);

    public Task<Result<CreditFile>> HandleAsync(VerifyIdentity operation, OperationContext context, CancellationToken ct)
    {
        Read[operation.Name] = operation.TaxId.Digits();
        return Task.FromResult<Result<CreditFile>>(operation.Name == "nobody"
            ? Error.Validation("probe.no_file", "No file.")
            : new CreditFile(operation.Name, operation.TaxId.Digits()[5..]));
    }
}

/// <summary>A value whose converter writes something new each time: a received request written again would differ from itself.</summary>
[JsonConverter(typeof(DriftingJson))]
[ValueObject(typeof(string))]
public readonly record struct Drifting(string Value);

internal sealed class DriftingJson : JsonConverter<Drifting>
{
    private static int _written;

    public override Drifting Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetString()!.Split('~')[0]);

    public override void Write(Utf8JsonWriter writer, Drifting value, JsonSerializerOptions options) =>
        writer.WriteStringValue($"{value.Value}~{Interlocked.Increment(ref _written)}");
}

[Operation("probe.pull_credit_noted", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record VerifyIdentityNoted(string Tenant, Drifting Note, [property: Secret] TaxId TaxId) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class VerifyIdentityNotedHandler : IOperationHandler<VerifyIdentityNoted, int>
{
    private static int _runs;

    public Task<Result<int>> HandleAsync(VerifyIdentityNoted operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<int>>(Interlocked.Increment(ref _runs));
}

/// <summary>
/// An input the handler reads and nothing else keeps, a value object's own converter writing it: <c>[property: Secret]</c>
/// on the member, so the value object needn't refuse to be written.
/// </summary>
public sealed class SecretInputTests : IAsyncDisposable
{
    private static readonly Member Ada = new("ada", "acme");
    private readonly Store _store = new();
    private readonly Outcomes _outcomes = new();
    private readonly ObservedBuffer _buffer = new("test", 100);
    private WebApplication? _app;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Name() => $"n{Guid.NewGuid():N}";

    private Dispatcher Build() =>
        DispatcherTests.Services(_store, _outcomes, more: s => s.AddSingleton(new ObservedEvents([_buffer], "9.9.9"))).GetRequiredService<Dispatcher>();

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }

    [Fact]
    public async Task The_handler_reads_it_and_the_audit_and_outcomes_keep_its_marker()
    {
        var name = Name();

        var pulled = await Build().SendAsync(new VerifyIdentity("acme", name, TaxId.Parse("123-45-6789")), Ada, Ct);

        Assert.Equal("6789", pulled.Value.LastFour);
        Assert.Equal("123456789", VerifyIdentityHandler.Read[name]);
        Assert.Equal($$"""{"tenant":"acme","name":"{{name}}","taxId":"[secret]"}""", Assert.Single(_store.Audited).Input);
        Assert.Equal($$"""{"tenant":"acme","name":"{{name}}","taxId":"[secret]"}""", Assert.Single(_outcomes.Seen).Input);
    }

    [Fact]
    public async Task Sent_as_json_the_handler_reads_it_and_a_refusals_event_keeps_its_marker()
    {
        var dispatcher = Build();
        var wire = JsonDocument.Parse("""{"tenant":"acme","name":"nobody","taxId":"987-65-4321"}""").RootElement;

        var refused = await dispatcher.SendFromClientAsync(Entry.Http, "probe.pull_credit", wire, Ada, Ct);

        Assert.Equal("probe.no_file", refused.Error!.Code);
        Assert.Equal("987654321", VerifyIdentityHandler.Read["nobody"]);
        Assert.True(_buffer.Reader.TryRead(out var observed));
        Assert.Equal("[secret]", observed.Input!.Value.GetProperty("taxId").GetString());
        Assert.DoesNotContain("4321", observed.Input.Value.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public void Every_schema_shows_it_write_only_as_the_scalar_its_converter_writes()
    {
        var schema = LeveeJson.Schema(typeof(VerifyIdentity))["properties"]!["taxId"]!;

        Assert.Equal((true, "string", TaxId.Format), (schema["writeOnly"]!.GetValue<bool>(), schema["type"]!.GetValue<string>(), schema["pattern"]!.GetValue<string>()));
    }

    [Fact]
    public async Task A_keys_kept_hash_holds_nothing_of_it()
    {
        var dispatcher = Build();
        var name = Name();

        var first = await dispatcher.SendAsync(new VerifyIdentity("acme", name, TaxId.Parse("123-45-6789")), Ada, "key-1", Ct);
        // Its hash is the input's with the secret as its marker: the same whatever the secret, so a repeat differing only in it
        // is the same request.
        var other = await dispatcher.SendAsync(new VerifyIdentity("acme", name, TaxId.Parse("111-22-3333")), Ada, "key-1", Ct);
        var mismatched = await dispatcher.SendAsync(new VerifyIdentity("acme", Name(), TaxId.Parse("123-45-6789")), Ada, "key-1", Ct);

        Assert.Equal(first.Value, other.Value);
        Assert.Equal(LeveeErrors.IdempotencyMismatch, mismatched.Error!.Code);
        var kept = Assert.Single(_store.Keys).Value.Hash;
        var secret = JsonDocument.Parse($$"""{"tenant":"acme","name":"{{name}}","taxId":"123456789"}""").RootElement;
        Assert.False(kept.AsSpan().SequenceEqual(Dispatcher.Hash(new WorkScope("acme", false), secret)));
        Assert.False(kept.AsSpan().SequenceEqual(Dispatcher.Hash(new WorkScope("acme", false), secret, byValue: true)));
    }

    [Theory]
    [InlineData("taxId")]
    [InlineData("TaxId")]
    public async Task A_keyed_repeat_of_the_same_json_is_the_same_request_whatever_a_converter_writes_anew(string member)
    {
        var dispatcher = Build();
        const string tenant = "acme";
        var wire = JsonDocument.Parse($$"""{"tenant":"{{tenant}}","note":"call back","{{member}}":"123-45-6789"}""").RootElement;

        var first = await dispatcher.SendFromClientAsync(Entry.Http, "probe.pull_credit_noted", wire, Ada, "key-1", Ct);
        var again = await dispatcher.SendFromClientAsync(Entry.Http, "probe.pull_credit_noted", wire, Ada, "key-1", Ct);

        Assert.Equal(first.Value.GetInt32(), again.Value.GetInt32());
        // The wire as received, the secret's place, however it was spelled, as its marker.
        var masked = JsonDocument.Parse($$"""{"tenant":"{{tenant}}","note":"call back","{{member}}":"[secret]"}""").RootElement;
        Assert.Equal(Dispatcher.Hash(new WorkScope(tenant, false), masked), Assert.Single(_store.Keys).Value.Hash);
    }

    [Fact]
    public async Task A_client_sends_it_and_the_handler_reads_it()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(_store)
            .AddSingleton<IAccessPolicy, TestAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration);
        _app = builder.Build();
        _app.MapLeveeOperations(_ => Ada);
        await _app.StartAsync(Ct);
        var client = new LeveeClient(new HttpClient(_app.GetTestServer().CreateHandler()) { BaseAddress = new Uri("http://platform") }, LeveeComposition.Catalog);
        var name = Name();

        var pulled = await client.SendAsync(new VerifyIdentity("acme", name, TaxId.Parse("123-45-6789")), Ct);

        Assert.Equal("6789", pulled.Value.LastFour);
        Assert.Equal("123456789", VerifyIdentityHandler.Read[name]);
        Assert.DoesNotContain("123456789", Assert.Single(_store.Audited).Input, StringComparison.Ordinal);
    }
}
