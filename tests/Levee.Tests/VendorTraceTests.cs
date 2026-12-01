using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Json;
using Levee.AspNetCore;
using Levee.Generated;
using Levee.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using OpenTelemetry;
using OpenTelemetry.Trace;

namespace Levee.Tests;

/// <summary>Reads a part's price from a vendor, and says what baggage its handler was running under.</summary>
[Operation("probe.priced", "member", Platform = true)]
public sealed record Priced(string Part) : IOperation<PricedView>;

public sealed record PricedView(decimal Price, string? Baggage);

// The provider is resolved by hand: every other host composing the probes registers no vendor.
internal sealed class PricedHandler(IServiceProvider services) : IOperationHandler<Priced, PricedView>
{
    public async Task<Result<PricedView>> HandleAsync(Priced operation, OperationContext context, CancellationToken ct) =>
        (await services.GetRequiredService<Vendor>().LookupAsync(operation.Part, ct))
            .Map(q => new PricedView(q.Price, Activity.Current?.GetBaggageItem(VendorTraceTests.BaggageKey)));
}

/// <summary>
/// A vendor over a real socket, keeping the trace headers each request for a part carried: .NET writes them beneath every
/// handler a fake primary would replace. Its first answer for <c>failsOnce</c> is a 503, so the call is sent again.
/// </summary>
internal sealed class HeardVendor : IAsyncDisposable
{
    private static readonly string[] TraceHeaders = ["traceparent", "tracestate", "baggage", "Request-Id", "Correlation-Context"];

    private readonly WebApplication _site;

    private HeardVendor(WebApplication site) => _site = site;

    public ConcurrentQueue<(string Part, Dictionary<string, string> Headers)> Heard { get; } = new();

    public Dictionary<string, string> Own => Assert.Single(Heard, h => h.Part == "own").Headers;

    public IReadOnlyList<Dictionary<string, string>> Provider => [.. Heard.Where(h => h.Part != "own").Select(h => h.Headers)];

    public Uri Address => new($"{_site.Urls.Single()}/v1/");

    public static async Task<HeardVendor> StartAsync(CancellationToken ct, string? failsOnce = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var vendor = new HeardVendor(builder.Build());
        vendor._site.MapGet("/v1/parts/{part}", (string part, HttpContext http) =>
        {
            vendor.Heard.Enqueue((part, TraceHeaders.Where(h => http.Request.Headers.ContainsKey(h))
                .ToDictionary(h => h, h => http.Request.Headers[h].ToString(), StringComparer.OrdinalIgnoreCase)));
            return part == failsOnce && vendor.Heard.Count(h => h.Part == part) == 1
                ? Results.StatusCode(StatusCodes.Status503ServiceUnavailable)
                : Results.Text("""{"part_number":"p","price":2}""", "application/json");
        });
        await vendor._site.StartAsync(ct);
        return vendor;
    }

    public async ValueTask DisposeAsync() => await _site.DisposeAsync();
}

/// <summary>
/// A vendor is a third party: it's sent no trace of the platform's (its id, a caller's <c>tracestate</c>) and no baggage, a
/// caller's or the app's, whatever primary handler the app configures and whatever instruments HttpClient. Each case is
/// checked against an HttpClient of the app's own, from the same process under the same trace, which carries them.
/// </summary>
// Alone: OpenTelemetry's HttpClient instrumentation is a listener of the process, which would write into another test's requests.
[Collection(nameof(ServerSpansAlone))]
public sealed class VendorTraceTests
{
    public const string BaggageKey = "user.id";
    private const string BaggageValue = "ada-baggage";
    private const string TraceState = "vendorx=s3cret";
    private static readonly ActivityTraceId CallerTrace = ActivityTraceId.CreateFromString("4bf92f3577b34da6a3ce929d0e0e4736");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum Primary
    {
        /// <summary>The factory's own.</summary>
        Default,

        /// <summary>The app's, told to propagate as .NET does by default.</summary>
        AppsSockets,

        /// <summary>The app's, a handler of its own around .NET's.</summary>
        Wrapped,

        /// <summary>Aspire's service defaults: a resilience handler on every client, which Levee takes out of a provider's.</summary>
        AspireDefaults,
    }

    [Theory]
    [InlineData(Primary.Default, false)]
    [InlineData(Primary.Default, true)]
    [InlineData(Primary.AppsSockets, false)]
    [InlineData(Primary.AppsSockets, true)]
    [InlineData(Primary.Wrapped, true)]
    [InlineData(Primary.AspireDefaults, true)]
    public async Task A_vendor_is_sent_no_trace_and_no_baggage(Primary primary, bool instrumented)
    {
        await using var vendor = await HeardVendor.StartAsync(Ct);
        var spans = new ConcurrentQueue<Activity>();
        using var tracing = instrumented
            ? Sdk.CreateTracerProviderBuilder().AddSource(LeveeTelemetry.ActivitySourceName).AddHttpClientInstrumentation()
                .AddProcessor(new Ended(spans)).Build()
            : null;
        var services = new ServiceCollection().AddLogging();
        if (primary == Primary.AspireDefaults)
        {
            services.ConfigureHttpClientDefaults(http => http.AddStandardResilienceHandler());
        }
        var client = services.AddLeveeProvider<Vendor>(http => http.BaseAddress = vendor.Address);
        _ = primary switch
        {
            Primary.AppsSockets => client.ConfigurePrimaryHttpMessageHandler(() =>
                new SocketsHttpHandler { ActivityHeadersPropagator = DistributedContextPropagator.CreateDefaultPropagator() }),
            Primary.Wrapped => client.ConfigurePrimaryHttpMessageHandler(() => new Passing { InnerHandler = new SocketsHttpHandler() }),
            _ => client,
        };
        await using var provider = services.BuildServiceProvider();

        using (Caller())
        {
            using var own = new HttpClient();
            (await own.GetAsync(new Uri(vendor.Address, "parts/own"), Ct)).Dispose();
            Assert.True((await provider.GetRequiredService<Vendor>().LookupAsync("p", Ct)).IsSuccess);
        }

        AssertCarried(vendor.Own);
        Assert.Empty(Assert.Single(vendor.Provider));
        if (instrumented)
        {
            // The call is still traced, by Levee's span, in the caller's trace.
            Assert.Equal(CallerTrace, Assert.Single(spans, s => s.DisplayName == "vendor lookup").TraceId);
        }
    }

    public enum Replaced
    {
        /// <summary>A fresh <c>SocketsHttpHandler</c>, propagating as .NET does by default.</summary>
        Sockets,

        /// <summary>An <c>HttpClientHandler</c> in a handler of the app's.</summary>
        WrappedHttpClientHandler,
    }

    /// <summary>
    /// A factory filter registered before Levee's runs its own after it, so it can put another transport in once Levee's filter
    /// has run: the transport is held as the call goes out on it.
    /// </summary>
    [Theory]
    [InlineData(Replaced.Sockets)]
    [InlineData(Replaced.WrappedHttpClientHandler)]
    public async Task A_transport_a_later_filter_puts_in_sends_no_trace_or_is_refused_before_anything_is_sent(Replaced replaced)
    {
        await using var vendor = await HeardVendor.StartAsync(Ct);
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IHttpMessageHandlerBuilderFilter>(new Replaces(replaced == Replaced.Sockets
            ? () => new SocketsHttpHandler()
            : () => new Passing { InnerHandler = new HttpClientHandler() }));
        services.AddLeveeProvider<Vendor>(http => http.BaseAddress = vendor.Address);
        await using var provider = services.BuildServiceProvider();

        using (Caller())
        {
            var call = provider.GetRequiredService<Vendor>().LookupAsync("p", Ct);
            if (replaced == Replaced.Sockets)
            {
                Assert.True((await call).IsSuccess);
            }
            else
            {
                var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => call);
                Assert.StartsWith("vendor's primary handler is an HttpClientHandler, which writes the current trace", refused.Message, StringComparison.Ordinal);
            }
        }

        Assert.All(vendor.Provider, Assert.Empty);
        Assert.Equal(replaced == Replaced.Sockets ? 1 : 0, vendor.Provider.Count);
    }

    [Fact]
    public async Task A_primary_HttpClientHandler_is_refused_before_anything_is_sent()
    {
        await using var vendor = await HeardVendor.StartAsync(Ct);
        var services = new ServiceCollection().AddLogging();
        services.AddLeveeProvider<Vendor>(http => http.BaseAddress = vendor.Address).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler());
        await using var provider = services.BuildServiceProvider();

        using (Caller())
        {
            // Its propagation is the process's, never one client's.
            using var own = new HttpClient(new HttpClientHandler());
            (await own.GetAsync(new Uri(vendor.Address, "parts/own"), Ct)).Dispose();
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetRequiredService<Vendor>().LookupAsync("p", Ct));
            Assert.StartsWith("vendor's primary handler is an HttpClientHandler, which writes the current trace", refused.Message, StringComparison.Ordinal);
        }

        AssertCarried(vendor.Own);
        Assert.Empty(vendor.Provider);
    }

    /// <summary>
    /// A caller's trace and baggage, as a request carries them to <c>/ops</c>: ASP.NET Core reads both into the request's span,
    /// and header propagation, on every client of the factory, copies them onto each request the handler makes. A named
    /// client of the app's sends them on; the vendor's call carries neither, on its first attempt or the one after a 503.
    /// </summary>
    [Fact]
    public async Task A_callers_trace_and_baggage_reach_the_handler_and_no_vendor_on_any_attempt()
    {
        await using var vendor = await HeardVendor.StartAsync(Ct, failsOnce: "p");
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddHeaderPropagation(o =>
        {
            o.Headers.Add("traceparent");
            o.Headers.Add("tracestate");
            o.Headers.Add("baggage");
        });
        builder.Services.ConfigureHttpClientDefaults(http => http.AddHeaderPropagation());
        builder.Services.AddHttpClient("own");
        builder.Services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, TestAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration)
            .AddLeveeProvider<Vendor>(http => http.BaseAddress = vendor.Address, o => o.RetryDelay = TimeSpan.Zero);
        await using var app = builder.Build();
        app.UseHeaderPropagation();
        app.MapLeveeOperations(_ => new Member("ada", "acme", Admin: true));
        app.MapGet("/own", async (IHttpClientFactory clients, CancellationToken ct) =>
        {
            (await clients.CreateClient("own").GetAsync(new Uri(vendor.Address, "parts/own"), ct)).Dispose();
            return Results.Ok();
        });
        await app.StartAsync(Ct);
        using var http = app.GetTestClient();

        using var own = await http.SendAsync(FromCaller(new HttpRequestMessage(HttpMethod.Get, "/own")), Ct);
        using var priced = await http.SendAsync(FromCaller(new HttpRequestMessage(HttpMethod.Post, "/ops/probe.priced") { Content = JsonContent.Create(new { part = "p" }) }), Ct);

        own.EnsureSuccessStatusCode();
        priced.EnsureSuccessStatusCode();
        Assert.Equal(BaggageValue, (await priced.Content.ReadFromJsonAsync<PricedView>(Ct))!.Baggage);
        AssertCarried(vendor.Own);
        Assert.Equal(2, vendor.Provider.Count);
        Assert.All(vendor.Provider, Assert.Empty);
        await app.StopAsync(Ct);
    }

    private static HttpRequestMessage FromCaller(HttpRequestMessage request)
    {
        request.Headers.Add("traceparent", $"00-{CallerTrace}-00f067aa0ba902b7-01");
        request.Headers.Add("tracestate", TraceState);
        request.Headers.Add("baggage", $"{BaggageKey}={BaggageValue}");
        return request;
    }

    /// <summary>What a request of the app's own carries from the caller: the control each case is checked against.</summary>
    private static void AssertCarried(Dictionary<string, string> heard)
    {
        Assert.Contains(CallerTrace.ToHexString(), heard["traceparent"], StringComparison.Ordinal);
        Assert.Equal(TraceState, heard["tracestate"]);
        Assert.Contains(BaggageValue, heard["baggage"], StringComparison.Ordinal);
    }

    /// <summary>The trace a caller sent: its id, its <c>tracestate</c>, and baggage naming who it is.</summary>
    private static Activity Caller()
    {
        var caller = new Activity("caller").SetParentId($"00-{CallerTrace}-00f067aa0ba902b7-01").AddBaggage(BaggageKey, BaggageValue).Start();
        caller.TraceStateString = TraceState;
        return caller;
    }

    private sealed class Passing : DelegatingHandler;

    private sealed class Replaces(Func<HttpMessageHandler> transport) : IHttpMessageHandlerBuilderFilter
    {
        public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next) => builder =>
        {
            next(builder);
            builder.PrimaryHandler = transport();
        };
    }

    private sealed class Ended(ConcurrentQueue<Activity> into) : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity data) => into.Enqueue(data);
    }
}
