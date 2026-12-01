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

/// <summary>A vendor over a real socket, keeping the trace headers each request carried: .NET writes them beneath every handler a fake primary would replace.</summary>
internal sealed class HeardVendor : IAsyncDisposable
{
    public static readonly string[] TraceHeaders = ["traceparent", "tracestate", "baggage", "Request-Id", "Correlation-Context"];

    private readonly WebApplication _site;

    private HeardVendor(WebApplication site) => _site = site;

    public ConcurrentQueue<Dictionary<string, string>> Heard { get; } = new();

    public Uri Address => new($"{_site.Urls.Single()}/v1/");

    public static async Task<HeardVendor> StartAsync(CancellationToken ct)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var vendor = new HeardVendor(builder.Build());
        vendor._site.MapGet("/v1/parts/{part}", (HttpContext http) =>
        {
            vendor.Heard.Enqueue(TraceHeaders.Where(h => http.Request.Headers.ContainsKey(h))
                .ToDictionary(h => h, h => http.Request.Headers[h].ToString(), StringComparer.OrdinalIgnoreCase));
            return Results.Text("""{"part_number":"p","price":2}""", "application/json");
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
        var client = services.AddLeveeProvider<Vendor>(http => http.BaseAddress = vendor.Address, o => o.RetryDelay = TimeSpan.Zero);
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

        var (ownHeard, providerHeard) = (vendor.Heard.First(), vendor.Heard.Last());
        Assert.Equal(2, vendor.Heard.Count);
        Assert.Contains(CallerTrace.ToHexString(), ownHeard["traceparent"], StringComparison.Ordinal);
        Assert.Contains(BaggageValue, ownHeard["baggage"], StringComparison.Ordinal);
        Assert.Empty(providerHeard);
        if (instrumented)
        {
            // The call is still traced, by Levee's span, in the caller's trace.
            Assert.Equal(CallerTrace, Assert.Single(spans, s => s.DisplayName == "vendor lookup").TraceId);
        }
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
            var refused = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<Vendor>());
            Assert.StartsWith("vendor's primary handler is an HttpClientHandler, which writes the current trace", refused.Message, StringComparison.Ordinal);
        }

        Assert.Contains(CallerTrace.ToHexString(), Assert.Single(vendor.Heard)["traceparent"], StringComparison.Ordinal);
    }

    /// <summary>
    /// A caller's trace and baggage, as a request carries them to <c>/ops</c>: ASP.NET Core reads both into the request's span,
    /// through the process's propagator, and the handler runs under them; its vendor call carries neither.
    /// </summary>
    [Fact]
    public async Task A_callers_baggage_reaches_the_handler_and_no_vendor()
    {
        await using var vendor = await HeardVendor.StartAsync(Ct);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, TestAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration)
            .AddLeveeProvider<Vendor>(http => http.BaseAddress = vendor.Address, o => o.RetryDelay = TimeSpan.Zero);
        await using var app = builder.Build();
        app.MapLeveeOperations(_ => new Member("ada", "acme", Admin: true));
        await app.StartAsync(Ct);
        using var http = app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/ops/probe.priced") { Content = JsonContent.Create(new { part = "p" }) };
        request.Headers.Add("traceparent", $"00-{CallerTrace}-00f067aa0ba902b7-01");
        request.Headers.Add("tracestate", TraceState);
        request.Headers.Add("baggage", $"{BaggageKey}={BaggageValue}");

        using var response = await http.SendAsync(request, Ct);

        response.EnsureSuccessStatusCode();
        Assert.Equal(BaggageValue, (await response.Content.ReadFromJsonAsync<PricedView>(Ct))!.Baggage);
        Assert.Empty(Assert.Single(vendor.Heard));
        await app.StopAsync(Ct);
    }

    /// <summary>The trace a caller sent: its id, its <c>tracestate</c>, and baggage naming who it is.</summary>
    private static Activity Caller()
    {
        var caller = new Activity("caller").SetParentId($"00-{CallerTrace}-00f067aa0ba902b7-01").AddBaggage(BaggageKey, BaggageValue).Start();
        caller.TraceStateString = TraceState;
        return caller;
    }

    private sealed class Passing : DelegatingHandler;

    private sealed class Ended(ConcurrentQueue<Activity> into) : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity data) => into.Enqueue(data);
    }
}
