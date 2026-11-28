using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>A vendor is reached by an adapter, behind a port, and only through its typed provider client.</summary>
public sealed class ProviderTests
{
    private static readonly MetadataReference Levee = MetadataReference.CreateFromFile(typeof(IOperation).Assembly.Location);
    private static readonly MetadataReference Http = MetadataReference.CreateFromFile(typeof(Levee.Http.ProviderClient<>).Assembly.Location);
    private static readonly MetadataReference Factory = MetadataReference.CreateFromFile(typeof(System.Net.Http.IHttpClientFactory).Assembly.Location);
    private static readonly MetadataReference Di =
        MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.DependencyInjection.IServiceCollection).Assembly.Location);

    private static Task<Probe.Output> Compile(string role, string source) =>
        Probe.CompileAsync(role, $$"""
            using System;
            using System.Net;
            using System.Net.Http;
            using System.Threading;
            using System.Threading.Tasks;
            using Levee;
            using Levee.Http;

            public sealed record Quote(string Part);

            [Provider("vendor")]
            public sealed class Vendor(ProviderClient<Vendor> vendor)
            {
                [ProviderAction("lookup", SafeToRepeat = true)]
                public Task<Result<Quote>> LookupAsync(CancellationToken ct) => vendor.SendAsync<Quote>(ProviderRequest.Get("q"), ct);
            }

            {{source}}
            """, "App", Levee, Http, Factory, Di);

    private static IEnumerable<string> Raw(Probe.Output output) =>
        output.Errors.Where(d => d.Id == "LEVEE023").Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture));

    [Theory]
    [InlineData("Kernel", true)]
    [InlineData("Contracts", true)]
    [InlineData("Domain", true)]
    [InlineData("Application", true)]
    [InlineData("Client", true)]
    [InlineData("Projection", true)]
    [InlineData("Adapter", false)]
    [InlineData("Infrastructure", false)]
    [InlineData("Composition", false)]
    [InlineData("Host", false)]
    [InlineData("TestSupport", false)]
    public async Task Only_what_reaches_a_vendor_or_composes_what_does_references_the_provider_client(string role, bool refused)
    {
        var output = await Probe.CompileAsync(role, "public static class Mine;", "App", Levee, Http);

        var reference = output.Errors.Where(d => d.Id == "LEVEE002").Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(refused, reference.Any(m => m.Contains("Levee.Http", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("public static class Calls { public static object Go() => new HttpClient(); }", "new HttpClient")]
    [InlineData("public static class Calls { public static object Go() => new HttpMessageInvoker(new SocketsHttpHandler()); }", "new HttpMessageInvoker")]
    [InlineData("public static class Calls { public static object Go(IHttpClientFactory f) => f.CreateClient(\"x\"); }", "IHttpClientFactory.CreateClient")]
    [InlineData("public static class Calls { public static object Go(IHttpClientFactory f) => f.CreateClient(); }", "HttpClientFactoryExtensions.CreateClient")]
    [InlineData("public static class Calls { public static Func<string, HttpClient> Go(IHttpClientFactory f) => f.CreateClient; }", "IHttpClientFactory.CreateClient")]
    [InlineData("public static class Calls { public static object Go(IHttpMessageHandlerFactory f) => f.CreateHandler(\"x\"); }", "IHttpMessageHandlerFactory.CreateHandler")]
    [InlineData("#pragma warning disable SYSLIB0014\npublic static class Calls { public static object Go() => new WebClient(); }", "new WebClient")]
    [InlineData("#pragma warning disable SYSLIB0014\npublic static class Calls { public static object Go() => WebRequest.Create(\"https://x\"); }", "WebRequest.Create")]
    [InlineData("public sealed class Typed(HttpClient http) { public Uri? At => http.BaseAddress; }", "Typed.http, a HttpClient,")]
    [InlineData("public sealed class Kept { private readonly Lazy<HttpClient> _http = new(() => null!); public object Http => _http; }", "Kept._http, a HttpClient,")]
    [InlineData("public sealed class Handed { public HttpClient? Http { get; init; } }", "Handed.Http, a HttpClient,")]
    [InlineData("public sealed class Maker(IHttpClientFactory clients) { public object Clients => clients; }", "Maker.clients, a IHttpClientFactory,")]
    [InlineData("public static class Calls { public static object Go(HttpClient http) => http; }", "Calls.http, a HttpClient,")]
    [InlineData("public static class Calls { public static object Go(Func<HttpClient> make) => make; }", "Calls.make, a HttpClient,")]
    [InlineData("public static class Calls { public static object Go(object held) => ((HttpClient)held).GetAsync(\"x\"); }", "HttpClient.GetAsync")]
    [InlineData("public static class Calls { public static object Go(object held) => ((HttpMessageInvoker)held).SendAsync(new HttpRequestMessage(), default); }", "HttpMessageInvoker.SendAsync")]
    [InlineData("public static class Calls { public static object Go(object held) => System.Net.Http.Json.HttpClientJsonExtensions.GetFromJsonAsync<Quote>((HttpClient)held, \"x\"); }", "HttpClientJsonExtensions.GetFromJsonAsync")]
    public async Task An_adapter_sends_no_http_around_a_typed_provider_client(string source, string named)
    {
        foreach (var role in new[] { "Adapter", "Infrastructure" })
        {
            var output = await Compile(role, source);

            Assert.Contains(Raw(output), m => m.StartsWith(named, StringComparison.Ordinal) && m.Contains($"in a {role} project", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("Composition")]
    [InlineData("Host")]
    [InlineData("Test")]
    public async Task What_composes_may_hold_a_client_of_its_own(string role)
    {
        var output = await Compile(role, "public sealed class Typed(HttpClient http) { public object Go() => new HttpClient(); public Uri? At => http.BaseAddress; }");

        Assert.Empty(Raw(output));
    }

    [Fact]
    public async Task A_provider_registered_with_a_delegate_that_sets_its_address_holds_no_client()
    {
        var output = await Compile("Adapter", """
            public static class Registration
            {
                public static Microsoft.Extensions.DependencyInjection.IServiceCollection AddVendor(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                {
                    LeveeProviderServiceCollectionExtensions.AddLeveeProvider<Vendor>(services, http => http.BaseAddress = new Uri("https://vendor.test/"));
                    return services;
                }

                public static void Configure(Action<HttpClient> configure) => configure(null!);
            }
            """);

        Assert.Empty(Raw(output));
    }

    [Fact]
    public async Task An_adapter_takes_its_typed_client_and_its_registration_authenticates_with_a_handler()
    {
        var output = await Compile("Adapter", """
            public sealed class Lookups(Vendor vendor)
            {
                public Task<Result<Quote>> FindAsync(CancellationToken ct) => vendor.LookupAsync(ct);
            }

            public sealed class Auth : DelegatingHandler
            {
                protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                {
                    request.Headers.Authorization = new("Bearer", "key");
                    return base.SendAsync(request, cancellationToken);
                }
            }

            public static class Primary { public static HttpMessageHandler Make() => new SocketsHttpHandler(); }
            """);

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task A_typed_client_sends_from_its_actions_wherever_in_them()
    {
        var output = await Compile("Adapter", """
            [Provider("other")]
            public sealed class Other(ProviderClient<Other> other)
            {
                [ProviderAction("later")]
                public Task<Result<Quote>> LaterAsync(CancellationToken ct)
                {
                    Task<Result<Quote>> Send() => other.SendAsync<Quote>(ProviderRequest.Get("q"), ct);
                    return Send();
                }

                [ProviderAction("read")]
                public Task<Result<Quote>> ReadAsync(CancellationToken ct) =>
                    other.SendAsync(ProviderRequest.Get("q"), reply => reply.Status == HttpStatusCode.OK ? reply.Read<Quote>() : reply.Unexpected(), ct);
            }
            """);

        Assert.Empty(output.Errors);
    }

    [Theory]
    [InlineData("""
        [Provider("other")]
        public sealed class Other(ProviderClient<Other> other)
        {
            public Task<Result<Quote>> PlainAsync(CancellationToken ct) => other.SendAsync<Quote>(ProviderRequest.Get("q"), ct);
        }
        """, "Other.PlainAsync sends through ProviderClient<Other>")]
    [InlineData("""
        [Provider("other")]
        public sealed class Other(ProviderClient<Other> other)
        {
            [ProviderAction("pretend")]
            public Task<Result<Quote>> PretendAsync(CancellationToken ct) => other.SendAsync<Quote>(ProviderRequest.Get("q"), ct, action: "LookupAsync");
        }
        """, "Other.PretendAsync, naming its action by hand,")]
    [InlineData("""
        public sealed class Around(ProviderClient<Vendor> vendor)
        {
            public Task<Result<Quote>> GoAsync(CancellationToken ct) => vendor.SendAsync<Quote>(ProviderRequest.Get("q"), ct);
        }
        """, "Around.GoAsync sends through ProviderClient<Vendor>")]
    [InlineData("""
        public sealed class Around(ProviderClient<Vendor> vendor)
        {
            public Func<ProviderRequest, CancellationToken, string, Task<Result<Quote>>> Send => vendor.SendAsync<Quote>;
        }
        """, "Around.get_Send, naming its action by hand,")]
    [InlineData("""
        public static class Helper
        {
            public static Task<Result<Quote>> ChargeAsync<T>(ProviderClient<T> client, CancellationToken ct) where T : class =>
                client.SendAsync<Quote>(ProviderRequest.Post("charges", new Quote("p")), ct, action: "LookupAsync");
        }
        """, "Helper.ChargeAsync, naming its action by hand, sends through ProviderClient<T>")]
    [InlineData("""
        public static class Helper
        {
            public static Task<Result<Quote>> ChargeAsync<T>(ProviderClient<T> client, CancellationToken ct) where T : class =>
                client.SendAsync<Quote>(ProviderRequest.Post("charges", new Quote("p")), ct);
        }
        """, "Helper.ChargeAsync sends through ProviderClient<T>")]
    [InlineData("""
        public abstract class Shared<TSelf>(ProviderClient<TSelf> client) where TSelf : class
        {
            [ProviderAction("lookup", SafeToRepeat = true)]
            public Task<Result<Quote>> LookupAsync(CancellationToken ct) => client.SendAsync<Quote>(ProviderRequest.Get("q"), ct);
        }
        """, "Shared.LookupAsync sends through ProviderClient<TSelf>")]
    public async Task A_send_outside_one_of_its_clients_actions_is_refused_wherever_it_is(string source, string named)
    {
        foreach (var role in new[] { "Adapter", "Infrastructure", "Composition" })
        {
            var output = await Compile(role, source);

            Assert.Contains(Raw(output), m => m.StartsWith(named, StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("""
        [ProviderAction("a")] public Task<Result<Unit>> GoAsync(CancellationToken ct) => other.SendAsync<Unit>(ProviderRequest.Get("a"), ct);
        [ProviderAction("b")] public Task<Result<Unit>> GoAsync(int times, CancellationToken ct) => other.SendAsync<Unit>(ProviderRequest.Get("b"), ct);
        """, "in methods named GoAsync", true)]
    [InlineData("""
        [ProviderAction("a")] public Task<Result<Unit>> OneAsync(CancellationToken ct) => other.SendAsync<Unit>(ProviderRequest.Get("a"), ct);
        [ProviderAction("a")] public Task<Result<Unit>> TwoAsync(CancellationToken ct) => other.SendAsync<Unit>(ProviderRequest.Get("b"), ct);
        """, "named 'a'", true)]
    [InlineData("""
        [ProviderAction("a")] public Task<Result<Unit>> OneAsync(CancellationToken ct) => other.SendAsync<Unit>(ProviderRequest.Get("a"), ct);
        [ProviderAction("b")] public Task<Result<Unit>> TwoAsync(CancellationToken ct) => other.SendAsync<Unit>(ProviderRequest.Get("b"), ct);
        public Task<Result<Unit>> OneAsync(int times, CancellationToken ct) => OneAsync(ct);
        """, "", false)]
    public async Task Each_action_has_a_method_and_a_name_of_its_own(string actions, string twice, bool refused)
    {
        var output = await Compile("Adapter", $$"""
            [Provider("other")]
            public sealed class Other(ProviderClient<Other> other)
            {
                {{actions}}
            }
            """);

        Assert.Equal(refused, Raw(output).Any(m => m.StartsWith($"Other declares more than one action {twice}", StringComparison.Ordinal)));
        Assert.Equal(refused ? 1 : 0, output.Errors.Length);
    }
}
