using System.Reflection;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// A vendor's body is held twice, by LEVEE023 over the source and by the client before a send: each case here goes through
/// both, and the two must agree.
/// </summary>
public sealed class VendorBodyParityTests
{
    private static readonly MetadataReference Http = MetadataReference.CreateFromFile(typeof(Levee.Http.ProviderClient<>).Assembly.Location);

    [Theory]
    [InlineData("public sealed record Quote(string Part);", "Quote", false)]
    [InlineData("public sealed record Quote(string Part) { [System.Text.Json.Serialization.JsonExtensionData] public System.Collections.Generic.Dictionary<string, object>? Rest { get; init; } }", "Quote", false)]
    [InlineData("[System.Text.Json.Serialization.JsonDerivedType(typeof(Card), \"card\")] public abstract record Pay; public sealed record Card(string Last4) : Pay;", "Pay", false)]
    [InlineData("", "Levee.Unit", false)]
    [InlineData("public sealed class Quote { public string? Part { get; set; } }", "Quote", true)]
    [InlineData("public readonly record struct Quote(string Part);", "Quote", true)]
    [InlineData("", "string", true)]
    [InlineData("", "System.Text.Json.JsonElement", true)]
    [InlineData("public sealed record Quote(string Part);", "System.Collections.Generic.List<Quote>", true)]
    [InlineData("", "object", true)]
    [InlineData("public sealed record Parts(int First) : System.Collections.Generic.IEnumerable<int> { public System.Collections.Generic.IEnumerator<int> GetEnumerator() { yield return First; } System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator(); }", "Parts", true)]
    [InlineData("[System.Text.Json.Serialization.JsonConverter(typeof(CodedConverter))] public sealed record Coded(string Value); public sealed class CodedConverter : System.Text.Json.Serialization.JsonConverter<Coded> { public override Coded Read(ref System.Text.Json.Utf8JsonReader reader, Type type, System.Text.Json.JsonSerializerOptions options) => new(reader.GetString()!); public override void Write(System.Text.Json.Utf8JsonWriter writer, Coded value, System.Text.Json.JsonSerializerOptions options) => writer.WriteStringValue(value.Value); }", "Coded", true)]
    public async Task The_build_and_the_client_agree_on_a_vendors_body(string types, string body, bool refused)
    {
        var name = $"Bodies{(types + body).GetHashCode(StringComparison.Ordinal):x8}";
        var output = await Probe.CompileAsync("Adapter", $$"""
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using Levee;
            using Levee.Http;

            {{types}}

            [Provider("vendor", Dev = DevUses.Sandbox)]
            public sealed class Vendor(ProviderClient<Vendor> vendor)
            {
                [ProviderAction("read", Acts.Reads)]
                public Task<Result<{{body}}>> ReadAsync(CancellationToken ct) => vendor.SendAsync(ProviderRequest.Get("q"), reply => reply.Read<{{body}}>(), ct);
            }

            public static class Named { public static Type Body => typeof({{body}}); }
            """, name, GeneratorTests.Levee, Http);
        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        var built = output.Errors.Any(e => e.Id == "LEVEE023" && e.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("as a vendor's body", StringComparison.Ordinal));

        using var image = new MemoryStream();
        Assert.True(output.Compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        var type = (Type)Assembly.Load(image.ToArray()).GetType("Named", throwOnError: true)!.GetProperty("Body")!.GetValue(null)!;
        var sent = Record.Exception(() => Levee.Http.VendorRecords.Hold(type)) is null;

        Assert.Equal(refused, built);
        Assert.Equal(!refused, sent);
    }

    [Theory]
    [InlineData("public enum Grant { ClientCredentials } public sealed record Form(Grant GrantType, string Id, int? Ttl, Guid Nonce, DateTimeOffset At, Uri Back);", false)]
    [InlineData("public sealed record Form(string Id) { [System.Text.Json.Serialization.JsonIgnore] public int[] Kept { get; init; } = []; }", false)]
    [InlineData("public sealed record Form(string[] Scopes);", true)]
    [InlineData("public sealed record Inner(string Id); public sealed record Form(Inner Client);", true)]
    [InlineData("public sealed record Form(object Any);", true)]
    [InlineData("public sealed record Form(System.Text.Json.JsonElement Raw);", true)]
    [InlineData("public sealed record Form(string Id) { [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))] public int Count { get; init; } }", true)]
    [InlineData("public abstract record Base(System.Collections.Generic.List<string> Tags); public sealed record Form(string Id) : Base([]);", true)]
    [InlineData("public sealed record Form(string Id) { [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string[]? Tags { get; init; } }", true)]
    [InlineData("public sealed record Form(string Id) { [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.Always)] public string[] Kept { get; init; } = []; }", false)]
    [InlineData("public sealed record Form(string Id) { [System.Text.Json.Serialization.JsonInclude] private string[] _scopes = []; }", true)]
    [InlineData("public sealed record Form(string Id) { [System.Text.Json.Serialization.JsonInclude] public string[] Scopes = []; }", true)]
    [InlineData("public sealed record Form(string Id) { [System.Text.Json.Serialization.JsonInclude] internal int Count { get; init; } }", false)]
    [InlineData("public sealed record Form(string Id) { [System.Text.Json.Serialization.JsonInclude] internal string[] Hidden { get; init; } = []; }", true)]
    public async Task The_build_and_the_client_agree_on_a_vendors_form(string types, bool refused)
    {
        var name = $"Forms{types.GetHashCode(StringComparison.Ordinal):x8}";
        var output = await Probe.CompileAsync("Adapter", $$"""
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using Levee;
            using Levee.Http;

            {{types}}

            [Provider("vendor", Dev = DevUses.Sandbox)]
            public sealed class Vendor(ProviderClient<Vendor> vendor)
            {
                [ProviderAction("token", Acts.Reads)]
                public Task<Result<Unit>> TokenAsync(Form form, CancellationToken ct) => vendor.SendAsync<Unit>(ProviderRequest.PostForm("token", form), ct);
            }

            public static class Named { public static Type Body => typeof(Form); }
            """, name, GeneratorTests.Levee, Http);
        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        var built = output.Errors.Any(e => e.Id == "LEVEE023" && e.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("as a vendor's form", StringComparison.Ordinal));

        using var image = new MemoryStream();
        Assert.True(output.Compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        var type = (Type)Assembly.Load(image.ToArray()).GetType("Named", throwOnError: true)!.GetProperty("Body")!.GetValue(null)!;
        var sent = Record.Exception(() => Levee.Http.VendorRecords.HoldForm(type)) is null;

        Assert.Equal(refused, built);
        Assert.Equal(!refused, sent);
    }
}
