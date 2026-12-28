using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>A vendor reached by its SDK: the provider's transport handed to the SDK and nowhere else, each SDK call made in an action.</summary>
public sealed class ProviderSdkTests
{
    private static readonly MetadataReference Levee = MetadataReference.CreateFromFile(typeof(IOperation).Assembly.Location);
    private static readonly MetadataReference Http = MetadataReference.CreateFromFile(typeof(Levee.Http.ProviderClient<>).Assembly.Location);

    /// <summary>A vendor's SDK, in shapes SDKs take an HttpClient in: AWS's factory, a constructor, an interface; and sinks of anyone's.</summary>
    private static readonly Lazy<Task<MetadataReference>> Sdk = new(async () => (await Probe.CompileAsync("", """
        using System.Net.Http;
        using System.Threading;
        using System.Threading.Tasks;

        namespace Acme.Sdk;

        public sealed class AcmeConfig;

        public abstract class AcmeHttpFactory
        {
            public abstract HttpClient CreateHttpClient(AcmeConfig config);
        }

        public interface IAcmeHttp
        {
            HttpClient Client();
        }

        public sealed class AcmeClient
        {
            public AcmeClient(HttpClient http) { }

            public AcmeClient(AcmeHttpFactory factory) { }

            public Task<string> ChargeAsync(string? key, CancellationToken ct) => Task.FromResult(key ?? "");
        }

        public static class Sink
        {
            public static void Keep(object value) { }

            public static void Hold<T>(T value) { }
        }
        """, "Acme.Sdk")).Reference());

    /// <summary>An app's own project, built with Levee: what it takes an HttpClient in is the app's, not a vendor's.</summary>
    private static readonly Lazy<Task<MetadataReference>> Helper = new(async () => (await Probe.CompileAsync("Infrastructure", """
        namespace App.Infrastructure;

        public static class Helper
        {
            public static void Take(System.Net.Http.HttpClient http) { }
        }
        """, "App.Infrastructure", Levee)).Reference());

    private static async Task<List<string>> Refused(string source)
    {
        var output = await Probe.CompileAsync("Adapter", $$"""
            using System;
            using System.Net.Http;
            using System.Threading;
            using System.Threading.Tasks;
            using Acme.Sdk;
            using Levee;
            using Levee.Http;

            {{source}}
            """, "App", Levee, Http, await Sdk.Value, await Helper.Value);
        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        return [.. output.Errors.Where(d => d.Id == "LEVEE023").Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))];
    }

    private const string Api = """
        [Provider("acme", Dev = DevUses.Sandbox)]
        public sealed class AcmeApi(ProviderClient<AcmeApi> acme, AcmeClient sdk)
        {
            [ProviderAction("charges.create", Acts.ByKey)]
            public Task<Result<string>> ChargeAsync([SendId] string sendId, CancellationToken ct) =>
                acme.SendAsync<string>(async (key, t) => await sdk.ChargeAsync(key, t), sendId, ct);

            [ProviderAction("charges.find", Acts.Reads)]
            public Task<Result<string>> FindAsync(CancellationToken ct) =>
                acme.SendAsync<string>(async t =>
                {
                    var found = await sdk.ChargeAsync(null, t);
                    return found.Length == 0 ? Error.Unavailable("acme.pending", "Acme is still making it.", TimeSpan.FromSeconds(5)) : found;
                }, ct);
        }
        """;

    [Theory]
    [InlineData("public override HttpClient CreateHttpClient(AcmeConfig config) => acme.Transport();")]
    [InlineData("public override HttpClient CreateHttpClient(AcmeConfig config) { return acme.Transport(); }")]
    public async Task The_transport_returned_from_a_vendors_factory_and_an_sdk_call_in_an_action_are_allowed(string factory)
    {
        var refused = await Refused($$"""
            {{Api}}

            public sealed class AcmeTransport(ProviderClient<AcmeApi> acme) : AcmeHttpFactory
            {
                {{factory}}
            }

            public sealed class AcmeHttp(ProviderClient<AcmeApi> acme) : IAcmeHttp
            {
                public HttpClient Client() => acme.Transport();
            }

            public sealed class AcmeHttpExplicit(ProviderClient<AcmeApi> acme) : IAcmeHttp
            {
                HttpClient IAcmeHttp.Client() => acme.Transport();
            }

            public sealed class AcmeMade(ProviderClient<AcmeApi> acme)
            {
                public AcmeClient Client() => new AcmeClient(acme.Transport());
            }
            """);

        Assert.Empty(refused);
    }

    [Theory]
    [InlineData("private readonly HttpClient _kept = acme.Transport();", "AcmeKeeps._kept")]
    [InlineData("public AcmeClient Client() { var http = acme.Transport(); return new AcmeClient(http); }", "AcmeKeeps.Client")]
    [InlineData("public void Keep() => Sink.Keep(acme.Transport());", "AcmeKeeps.Keep")]
    [InlineData("public void Hold() => Sink.Hold(acme.Transport());", "AcmeKeeps.Hold")]
    [InlineData("public void Take() => App.Infrastructure.Helper.Take(acme.Transport());", "AcmeKeeps.Take")]
    [InlineData("public Func<HttpClient> Later() => acme.Transport;", "AcmeKeeps.Later")]
    [InlineData("public Task<HttpResponseMessage> Send() => acme.Transport().GetAsync(\"https://acme.test/\");", "AcmeKeeps.Send")]
    public async Task The_transport_kept_used_or_handed_to_anything_but_a_vendors_sdk_is_refused(string member, string where)
    {
        var refused = await Refused($$"""
            {{Api}}

            public sealed class AcmeKeeps(ProviderClient<AcmeApi> acme)
            {
                {{member}}
            }
            """);

        Assert.Contains(refused, m => m.StartsWith($"{where} keeps or uses the transport ProviderClient<AcmeApi>.Transport() makes", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("private readonly HttpClient _kept = acme.Transport();", "public override HttpClient CreateHttpClient(AcmeConfig config) => _kept;", "AcmeKeeps._kept")]
    [InlineData("private HttpClient Kept { get; } = acme.Transport();", "public override HttpClient CreateHttpClient(AcmeConfig config) => Kept;", "AcmeKeeps.Kept")]
    public async Task A_transport_kept_for_a_vendors_factory_is_refused_once_as_the_transport(string kept, string handed, string where)
    {
        var refused = await Refused($$"""
            {{Api}}

            public sealed class AcmeKeeps(ProviderClient<AcmeApi> acme) : AcmeHttpFactory
            {
                {{kept}}

                {{handed}}
            }
            """);

        Assert.StartsWith($"{where} keeps or uses the transport ProviderClient<AcmeApi>.Transport() makes", Assert.Single(refused), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_field_holding_a_client_made_otherwise_is_still_refused_as_held() =>
        Assert.Contains(await Refused($$"""
            {{Api}}

            public sealed class AcmeKeeps : AcmeHttpFactory
            {
                private readonly HttpClient _kept = new();

                public override HttpClient CreateHttpClient(AcmeConfig config) => _kept;
            }
            """), m => m.StartsWith("AcmeKeeps._kept, an HttpClient,", StringComparison.Ordinal));

    [Theory]
    [InlineData("=> (HttpClient)_held;")]
    [InlineData("{ Func<HttpClient> made = () => acme.Transport(); return made(); }")]
    public async Task A_vendors_factory_returning_anything_but_the_transport_is_refused(string body)
    {
        var refused = await Refused($$"""
            {{Api}}

            public sealed class AcmeTransport(ProviderClient<AcmeApi> acme, object _held) : AcmeHttpFactory
            {
                public override HttpClient CreateHttpClient(AcmeConfig config) {{body}}
            }
            """);

        Assert.Contains(refused, m => m.Contains("keeps or uses the transport", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_sdk_call_keyed_by_nothing_by_a_key_made_where_its_sent_or_done_once_is_refused()
    {
        var refused = await Refused("""
            [Provider("acme", Dev = DevUses.Sandbox)]
            public sealed class AcmeApi(ProviderClient<AcmeApi> acme, AcmeClient sdk)
            {
                [ProviderAction("charges.keyless", Acts.ByKey)]
                public Task<Result<string>> KeylessAsync(CancellationToken ct) =>
                    acme.SendAsync<string>(async t => await sdk.ChargeAsync(null, t), ct);

                [ProviderAction("charges.fresh", Acts.ByKey)]
                public Task<Result<string>> FreshAsync(CancellationToken ct) =>
                    acme.SendAsync<string>(async (_, t) => await sdk.ChargeAsync(null, t), Guid.NewGuid().ToString(), ct);

                [ProviderAction("charges.once", Acts.Once)]
                public Task<Result<string>> OnceAsync([SendId] string sendId, CancellationToken ct) =>
                    acme.SendAsync<string>(async (key, t) => await sdk.ChargeAsync(key, t), sendId, ct);

                [ProviderAction("charges.find", Acts.Reads)]
                public Task<Result<string>> FindAsync([SendId] string sendId, CancellationToken ct) =>
                    acme.SendAsync<string>(async (key, t) => await sdk.ChargeAsync(key, t), sendId, ct);

                public Task<Result<string>> OutsideAsync(CancellationToken ct) =>
                    acme.SendAsync<string>(async t => await sdk.ChargeAsync(null, t), ct);
            }
            """);

        Assert.Contains(refused, m => m.StartsWith("AcmeApi.KeylessAsync is held to its key, and makes its SDK call with none", StringComparison.Ordinal)
            && m.Contains("Fix: hand Levee the send id, a [SendId] parameter, and the SDK the key its call is handed: acme.SendAsync<YourSdkResult>(", StringComparison.Ordinal));
        Assert.Contains(refused, m => m.StartsWith("AcmeApi.FreshAsync sends an idempotency key made of Guid.NewGuid()", StringComparison.Ordinal)
            && m.Contains("or SendAsync(<yourSdkCall>, sendId, ct) for an SDK's call)", StringComparison.Ordinal));
        Assert.Contains(refused, m => m.StartsWith("AcmeApi.OnceAsync acts once (Acts.Once), and makes its SDK call without the read that says whether an earlier send of its key landed", StringComparison.Ordinal));
        Assert.Contains(refused, m => m.StartsWith("AcmeApi.FindAsync isn't held to a key, and sends an idempotency key", StringComparison.Ordinal));
        Assert.Contains(refused, m => m.StartsWith("AcmeApi.OutsideAsync sends through ProviderClient<AcmeApi> outside one of AcmeApi's actions", StringComparison.Ordinal));
        Assert.Equal(5, refused.Count);
    }

    [Fact]
    public async Task An_sdk_call_done_once_with_its_landed_read_is_allowed_and_its_key_is_held()
    {
        var refused = await Refused("""
            [Provider("acme", Dev = DevUses.Sandbox)]
            public sealed class AcmeApi(ProviderClient<AcmeApi> acme, AcmeClient sdk)
            {
                [ProviderAction("mail.send", Acts.Once)]
                public Task<Result<string>> SendAsync([SendId] string sendId, CancellationToken ct) =>
                    acme.SendAsync<string>(async t => await sdk.ChargeAsync(null, t), sendId, c => LandedAsync(sendId, c), ct);

                [ProviderAction("mail.fresh", Acts.Once)]
                public Task<Result<string>> FreshAsync([SendId] string sendId, CancellationToken ct) =>
                    acme.SendAsync<string>(async t => await sdk.ChargeAsync(null, t), Guid.NewGuid().ToString(), c => LandedAsync(sendId, c), ct);

                [ProviderAction("mail.find", Acts.Reads)]
                public Task<Result<Landing<string>>> LandedAsync([SendId] string sendId, CancellationToken ct) =>
                    acme.SendAsync<Landing<string>>(async t => Landing.Of(await sdk.ChargeAsync(sendId, t)), ct);
            }
            """);

        Assert.StartsWith("AcmeApi.FreshAsync sends an idempotency key made of Guid.NewGuid()", Assert.Single(refused), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_sdk_call_answering_unavailable_without_the_vendors_wait_is_refused_inline_or_handed_as_a_method()
    {
        var refused = await Refused("""
            [Provider("acme", Dev = DevUses.Sandbox)]
            public sealed class AcmeApi(ProviderClient<AcmeApi> acme, AcmeClient sdk)
            {
                [ProviderAction("charges.inline", Acts.Reads)]
                public Task<Result<string>> InlineAsync(CancellationToken ct) =>
                    acme.SendAsync<string>(async t =>
                    {
                        var found = await sdk.ChargeAsync(null, t);
                        return found.Length == 0 ? Error.Unavailable("acme.pending", "Acme is still making it.") : found;
                    }, ct);

                [ProviderAction("charges.handed", Acts.Reads)]
                public Task<Result<string>> HandedAsync(CancellationToken ct) => acme.SendAsync<string>(FindAsync, ct);

                private async Task<Result<string>> FindAsync(CancellationToken ct)
                {
                    var found = await sdk.ChargeAsync(null, ct);
                    return found.Length == 0 ? Error.Unavailable("acme.pending", "Acme is still making it.") : found;
                }
            }
            """);

        Assert.Equal(2, refused.Count(m => m.Contains("'s SDK call answers Error.Unavailable", StringComparison.Ordinal)));
        Assert.Contains(refused, m => m.StartsWith("AcmeApi.InlineAsync's SDK call answers Error.Unavailable", StringComparison.Ordinal));
        Assert.Contains(refused, m => m.StartsWith("AcmeApi.FindAsync's SDK call answers Error.Unavailable", StringComparison.Ordinal));
    }
}
