using System.Net;
using System.Net.Sockets;
using System.Text;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Levee.Tests;

/// <summary>
/// Where a tenant's endpoint may send: its URL judged by its syntax as it's taken, every address its host resolves to judged
/// as each connection is made, Levee's own transport carrying nothing of the platform's, and loopback Development's alone.
/// </summary>
public sealed class TenantEndpointTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Every address a tenant may not reach, each as an IP literal in a URL and as a host's answer.</summary>
    public static TheoryData<string> Refused => new()
    {
        "0.0.0.0", "0.1.2.3", "10.0.0.7", "100.64.0.1", "100.127.255.254", "127.0.0.1", "127.255.255.254", "169.254.0.1",
        "169.254.169.254", "172.16.0.1", "172.31.255.254", "192.168.1.1", "224.0.0.1", "239.255.255.250", "240.0.0.1",
        "255.255.255.255", "::", "::1", "::ffff:10.0.0.7", "::ffff:127.0.0.1", "::ffff:169.254.169.254", "::ffff:8.8.8.8",
        "::ffff:0:a00:7", "::a00:7", "64:ff9b::a00:7", "64:ff9b::808:808", "64:ff9b:1::1", "2002:a00:7::1", "2002:808:808::1",
        "2001:0:4136:e378::1", "fc00::1", "fd00:ec2::254", "fdff::1", "fe80::1", "febf::1", "fec0::1", "ff02::1",
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void An_address_a_tenant_may_not_reach_is_refused_as_a_literal_and_as_an_answer(string address)
    {
        var parsed = IPAddress.Parse(address);
        var literal = parsed.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{address}]" : address;

        var taken = TenantEndpoint.Of($"https://{literal}/hooks");

        Assert.Equal(LeveeErrors.ProviderEndpointRefused, taken.Error?.Code);
        Assert.Equal(ErrorKind.Validation, taken.Error?.Kind);
        Assert.NotNull(EndpointAddresses.Why(parsed));
    }

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("93.184.216.34")]
    [InlineData("100.63.255.255")]
    [InlineData("100.128.0.1")]
    [InlineData("172.32.0.1")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("2a00:1450::1")]
    public void A_public_address_is_taken(string address)
    {
        Assert.Null(EndpointAddresses.Why(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("http://hooks.example.com/in", "it isn't https")]
    [InlineData("https://user:pass@hooks.example.com/in", "user info")]
    [InlineData("https://hooks.example.com/in#frag", "fragment")]
    [InlineData("https://hooks.example.com/in#", "fragment")]
    [InlineData("/in", "absolute URL")]
    [InlineData("hooks.example.com/in", "absolute URL")]
    [InlineData("", "empty")]
    [InlineData("ftp://hooks.example.com/", "it isn't https")]
    [InlineData("https://2130706433/", "loopback")]
    [InlineData("https://0x7f.0.0.1/", "loopback")]
    [InlineData("https://0177.0.0.1/", "loopback")]
    [InlineData("https://127.1/", "loopback")]
    [InlineData("https://[::ffff:7f00:1]/", "mapped")]
    public void A_url_that_isnt_an_endpoint_is_refused_without_quoting_it(string url, string why)
    {
        var taken = TenantEndpoint.Of(url);

        Assert.Equal(LeveeErrors.ProviderEndpointRefused, taken.Error?.Code);
        Assert.Contains(why, taken.Error!.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("pass", taken.Error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://hooks.example.com/in?token=abc", "https://hooks.example.com")]
    [InlineData("HTTPS://Hooks.Example.COM:443/In", "https://hooks.example.com")]
    [InlineData("https://hooks.example.com:8443/in", "https://hooks.example.com:8443")]
    [InlineData("https://[2606:4700:4700::1111]/in", "https://[2606:4700:4700::1111]")]
    [InlineData("https://localhost:5001/in", "https://localhost:5001")]
    public void An_endpoint_is_shown_by_its_origin_alone(string url, string origin)
    {
        var endpoint = TenantEndpoint.Of(url).Value;

        Assert.Equal(origin, endpoint.Origin);
        Assert.Equal(origin, endpoint.ToString());
    }

    [Theory]
    [InlineData("https://hooks.example.com/in?token=abc")]
    [InlineData("https://hooks.example.com/in?token=abc#AAAA")]
    [InlineData("https://hooks.example.com/#AAAA")]
    [InlineData("HTTPS://Hooks.Example.com#AAAA")]
    [InlineData("https://10.0.0.7#AAAA")]
    public void Text_that_isnt_a_stored_endpoint_reads_as_one_that_wont_open_and_keeps_no_origin_it_could_name(string stored)
    {
        var read = TenantEndpoint.Read(stored);

        Assert.Null(read.Ciphertext);
        Assert.Equal(TenantEndpoint.Unreadable, read.Origin);
    }

    [Fact]
    public void A_stored_endpoint_shows_its_canonical_origin()
    {
        var read = TenantEndpoint.Read("https://hooks.example.com:8443#AAAA");

        Assert.Equal("https://hooks.example.com:8443", read.Origin);
        Assert.NotNull(read.Ciphertext);
    }

    [Fact]
    public async Task Every_answer_is_vetted_and_one_refused_refuses_the_rest()
    {
        var resolver = new Answers { ["hooks.test"] = ["93.184.216.34", "10.0.0.7"], ["empty.test"] = [] };
        var guard = new EndpointGuard(resolver);

        var mixed = await Assert.ThrowsAsync<DestinationRefusedException>(() => guard.VetAsync("hooks.test", localhost: false, Ct));
        await Assert.ThrowsAsync<DestinationRefusedException>(() => guard.VetAsync("empty.test", localhost: false, Ct));
        var literal = await Assert.ThrowsAsync<DestinationRefusedException>(() => guard.VetAsync("[fd00:ec2::254]", localhost: false, Ct));

        Assert.Equal("private", mixed.Why);
        Assert.Contains("unique-local", literal.Why, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Loopback_is_reached_only_where_localhost_is_declared_and_nothing_else_private_is()
    {
        var guard = new EndpointGuard(new Answers { ["localhost"] = ["127.0.0.1", "::1"], ["lan.test"] = ["192.168.1.7"], ["meta.test"] = ["169.254.169.254"] });

        Assert.Equal(2, (await guard.VetAsync("localhost", localhost: true, Ct)).Length);
        await Assert.ThrowsAsync<DestinationRefusedException>(() => guard.VetAsync("localhost", localhost: false, Ct));
        await Assert.ThrowsAsync<DestinationRefusedException>(() => guard.VetAsync("lan.test", localhost: true, Ct));
        await Assert.ThrowsAsync<DestinationRefusedException>(() => guard.VetAsync("meta.test", localhost: true, Ct));
        Assert.NotNull(EndpointAddresses.Why(IPAddress.Parse("::ffff:127.0.0.1"), loopback: true));
    }

    [Fact]
    public async Task Each_connection_resolves_again_so_a_host_that_rebinds_to_a_private_address_is_refused_as_it_connects()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var accepted = 0;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                using var socket = await listener.AcceptSocketAsync(Ct);
                Interlocked.Increment(ref accepted);
            }
        }, Ct);
        var resolver = new Answers { ["rebind.test"] = ["127.0.0.1"] };
        using var http = Transport(resolver, localhost: true);

        // Loopback is reached (Development's localhost), so the connection is made: its TLS fails against a bare socket.
        var first = await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync($"https://rebind.test:{port}/", Ct));
        resolver["rebind.test"] = ["10.0.0.7"];
        var second = await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync($"https://rebind.test:{port}/", Ct));

        Assert.Null(DestinationRefusedException.In(first));
        Assert.Equal("private", DestinationRefusedException.In(second)?.Why);
        Assert.Equal(2, resolver.Asked);
        Assert.Equal(1, Volatile.Read(ref accepted));
    }

    [Fact]
    public async Task Without_localhost_declared_loopback_is_refused_before_anything_connects()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var http = Transport(new Answers { ["localhost"] = ["127.0.0.1"] }, localhost: false);

        var refused = await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync($"https://localhost:{port}/", Ct));

        Assert.Equal("loopback", DestinationRefusedException.In(refused)?.Why);
        Assert.False(listener.Pending());
    }

    [Fact]
    public void Levees_own_transport_holds_and_anything_of_the_platforms_on_it_is_named()
    {
        var provider = Registration();
        using var services = Services(new Answers());
        SocketsHttpHandler Made() => EndpointTransport.Make(services, provider);

        Assert.Null(EndpointTransport.Unheld(Made(), provider));
        Assert.Contains("not the one Levee makes", EndpointTransport.Unheld(new SocketsHttpHandler(), provider), StringComparison.Ordinal);
        Assert.Contains("not the one Levee makes", EndpointTransport.Unheld(Made(), Registration()), StringComparison.Ordinal);
        foreach (var (change, named) in new (Action<SocketsHttpHandler>, string)[]
        {
            (h => h.UseProxy = true, "proxy"),
            (h => h.Proxy = new WebProxy("http://proxy.test"), "proxy"),
            (h => h.DefaultProxyCredentials = new NetworkCredential("u", "p"), "proxy"),
            (h => h.UseCookies = true, "cookies"),
            (h => h.Credentials = new NetworkCredential("u", "p"), "credentials"),
            (h => h.AllowAutoRedirect = true, "redirects"),
            (h => h.PlaintextStreamFilter = (context, _) => ValueTask.FromResult(context.PlaintextStream), "filter"),
            (h => h.SslOptions.LocalCertificateSelectionCallback = (_, _, _, _, _) => null!, "client certificate"),
            (h => h.ConnectCallback = null, "past the callback"),
            (h => h.ConnectCallback = (_, _) => ValueTask.FromException<Stream>(new IOException()), "past the callback"),
            (h => h.SslOptions.RemoteCertificateValidationCallback = (_, _, _, errors) => errors == System.Net.Security.SslPolicyErrors.None, "its own way"),
        })
        {
            var handler = Made();
            change(handler);
            Assert.Contains(named, EndpointTransport.Unheld(handler, provider), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("Testing")]
    public async Task Localhost_is_refused_at_start_anywhere_but_Development(string environment)
    {
        var problems = await EndpointsAtStart.Instance.ProblemsAsync(Started(environment, localhost: true), Ct);

        Assert.Contains($"the environment is {environment}", Assert.Single(problems), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Localhost_starts_in_Development_and_an_endpoint_provider_without_it_starts_anywhere()
    {
        Assert.Empty(await EndpointsAtStart.Instance.ProblemsAsync(Started("Development", localhost: true), Ct));
        Assert.Empty(await EndpointsAtStart.Instance.ProblemsAsync(Started("Production", localhost: false), Ct));
    }

    [Fact]
    public void A_billed_action_or_a_token_is_refused_as_its_endpoint_client_is_registered()
    {
        var billed = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeEndpointProvider<BilledHooks>());
        var tokened = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeEndpointProvider<Hooks>()
            .AddLeveeClientCredentials<object>(_ => new ClientCredentials(new Uri("https://auth.test/token"), "id", "secret")));

        Assert.Contains("isn't a vendor the platform pays", billed.Message, StringComparison.Ordinal);
        Assert.Contains("client credentials", tokened.Message, StringComparison.Ordinal);
        _ = new ServiceCollection().AddLeveeEndpointProvider<Hooks>();
        // A vendor's own header of these names is its contract: refused only on a send that's signed.
        _ = new ServiceCollection().AddLeveeProvider<StampedHooks>(http => http.BaseAddress = new Uri("https://v.test/"));
        _ = new ServiceCollection().AddLeveeProvider<IdHooks>(http => http.BaseAddress = new Uri("https://v.test/"));
    }

    // standardwebhooks.com's published vector, signed as Levee signs a send, under it and a second slot of a rotation.
    [Fact]
    public void A_send_is_signed_as_the_specifications_vector_under_every_live_slot()
    {
        var secret = Convert.FromBase64String("MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw");
        var other = new byte[32];

        var signature = Signing.Sign("msg_p5jXN8AQM9LWM0D4loKWxJek", "1614265330", Encoding.UTF8.GetBytes("""{"test": 2432232314}"""),
            [Convert.ToBase64String(other), Convert.ToBase64String(secret)]);

        Assert.Equal(2, signature.Split(' ').Length);
        Assert.EndsWith(" v1,g0hM9SsE+OTPJTGt/tmIKtSyZlE3uFJELVlNIOLJ1OE=", signature, StringComparison.Ordinal);
    }

    [Fact]
    public void A_credential_opens_for_an_endpoint_only_from_its_row_and_held_to_the_origin_it_goes_to()
    {
        var slot = new SealedSlot("db", "public", "hooks", "secret", Guid.CreateVersion7());
        static ISealed Held(SealedSlot at, string? origin) => ((ISealed)Sealed<EndpointSecret>.Read([1])).Bind([1], at, null, typeof(object), origin, platform: false);
        var endpoint = new OpenedEndpoint(new Uri("https://b.test/in"), "https://b.test", slot with { Column = "endpoint" });

        EndpointChecks.Hold(Held(slot, "https://b.test"), endpoint, "hooks", "deliver", "c");
        EndpointChecks.Hold(Held(slot, null), null, "vendor", "look", "c");
        // Loaded before another transaction moved the endpoint, sent to where it points after: refused before anything opens.
        Assert.Throws<InvalidOperationException>(() => EndpointChecks.Hold(Held(slot, "https://a.test"), endpoint, "hooks", "deliver", "c"));
        Assert.Throws<InvalidOperationException>(() => EndpointChecks.Hold(Held(slot with { Key = Guid.CreateVersion7() }, "https://b.test"), endpoint, "hooks", "deliver", "c"));
        Assert.Throws<InvalidOperationException>(() => EndpointChecks.Hold(Held(slot, null), endpoint, "hooks", "deliver", "c"));
        Assert.Throws<InvalidOperationException>(() => EndpointChecks.Hold(Held(slot, "https://b.test"), null, "vendor", "look", "c"));
    }

    private static HttpClient Transport(Answers resolver, bool localhost)
    {
        var services = Services(resolver);
        return new HttpClient(EndpointTransport.Make(services, Registration(localhost)));
    }

    private static ServiceProvider Services(Answers resolver) =>
        new ServiceCollection().AddSingleton<IEndpointResolver>(resolver).AddSingleton<EndpointGuard>().BuildServiceProvider();

    private static ProviderRegistration Registration(bool localhost = false) =>
        ProviderRegistration.Of<Hooks>(new ProviderOptions()) with { Endpoint = true, Localhost = localhost };

    private static ServiceProvider Started(string environment, bool localhost) =>
        new ServiceCollection()
            .AddSingleton<IHostEnvironment>(new Environment(environment))
            .AddSingleton(Registration(localhost))
            .BuildServiceProvider();

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "tests";
        public string ContentRootPath { get; set; } = "/";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    /// <summary>A host's answers, as a test changes them between connections, and how many times it was asked.</summary>
    private sealed class Answers : Dictionary<string, string[]>, IEndpointResolver
    {
        private int _asked;

        public int Asked => Volatile.Read(ref _asked);

        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct)
        {
            Interlocked.Increment(ref _asked);
            return Task.FromResult(this[host].Select(IPAddress.Parse).ToArray());
        }
    }

    [Provider("hooks")]
    private sealed class Hooks(ProviderClient<Hooks> hooks)
    {
        [ProviderAction("deliver", Acts.ByKey)]
        public Task<Result<Unit>> DeliverAsync(TenantEndpoint endpoint, string key, CancellationToken ct) =>
            hooks.SendAsync<Unit>(ProviderRequest.Post(endpoint, new { key }).WithIdempotencyKey(key), ct);
    }

    [Provider("billed_hooks")]
    private sealed class BilledHooks(ProviderClient<BilledHooks> hooks)
    {
        [ProviderAction("deliver", Acts.Reads, Billed = true)]
        public Task<Result<Unit>> DeliverAsync(TenantEndpoint endpoint, CancellationToken ct) => hooks.SendAsync<Unit>(ProviderRequest.Post(endpoint), ct);
    }

    [Provider("stamped_hooks")]
    private sealed class StampedHooks(ProviderClient<StampedHooks> hooks)
    {
        [ProviderAction("deliver", Acts.ByKey, KeyHeader = "Webhook-Timestamp")]
        public Task<Result<Unit>> DeliverAsync(string key, CancellationToken ct) => hooks.SendAsync<Unit>(ProviderRequest.Post("in").WithIdempotencyKey(key), ct);
    }

    [Provider("id_hooks")]
    private sealed class IdHooks(ProviderClient<IdHooks> hooks)
    {
        [ProviderAction("deliver", Acts.Reads, Billed = true, SendIdHeader = "webhook-id")]
        public Task<Result<Unit>> DeliverAsync(CancellationToken ct) => hooks.SendAsync<Unit>(ProviderRequest.Post("in"), ct);
    }
}

[Credential]
public sealed partial record EndpointSecret([property: Secret] string Secret);
