using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Levee.AspNetCore;
using Levee.Generated;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Trace;

namespace Levee.Tests;

// Alone: a case sets the process's propagator or ASP.NET Core's switch, which another test's host would read.
[CollectionDefinition(nameof(ServerSpansAlone), DisableParallelization = true)]
public sealed class ServerSpansAlone;

/// <summary>
/// What an exporter wired as the docs and the scaffold wire it (OpenTelemetry's SDK, and its ASP.NET Core instrumentation)
/// ships for a Levee app: the route each request matched and how it ended, never a value it carried or who sent it.
/// </summary>
[Collection(nameof(ServerSpansAlone))]
public sealed class ServerSpanTests
{
    private const string Token = "tok_7f3a9c1e";
    // A tenant's own host name, its user's browser and address: each names who called.
    private const string Host = "acme-server-spans";
    private const string Agent = "Mozilla/5.0 (ada-server-spans)";
    private const string Address = "203.0.113.7";
    private const string Scheme = "acme-secret";

    // Bounded by the app's routes and types or by HTTP itself.
    private static readonly string[] Kept =
        ["error.type", "http.request.method", "http.response.status_code", "http.route", "network.protocol.version", "url.path", "url.scheme"];

    public enum Wiring
    {
        /// <summary>As the scaffold and the docs wire it.</summary>
        Instrumented,

        /// <summary>A propagator that picks another parent: OpenTelemetry replaces the host's span with one of its own.</summary>
        ReplacedByOpenTelemetry,

        /// <summary>ASP.NET Core's own tags (its switch off), the source subscribed by name, no instrumentation.</summary>
        AspNetCoreNative,

        /// <summary>A host serving only the app's own API: a Projection's routes, no <c>/ops</c>.</summary>
        NoLeveeRoutes,
    }

    [Theory]
    [InlineData(Wiring.Instrumented)]
    [InlineData(Wiring.ReplacedByOpenTelemetry)]
    [InlineData(Wiring.AspNetCoreNative)]
    [InlineData(Wiring.NoLeveeRoutes)]
    public async Task No_exported_span_holds_a_value_a_request_carried_or_names_its_caller(Wiring wiring)
    {
        var propagator = Propagators.DefaultTextMapPropagator;
        var elsewhere = ActivityTraceId.CreateRandom();
        var native = AppContext.TryGetSwitch(NativeTags, out var suppressed) ? suppressed : (bool?)null;
        if (wiring == Wiring.ReplacedByOpenTelemetry)
        {
            Sdk.SetDefaultTextMapPropagator(new ElsewhereParent(elsewhere));
        }
        if (wiring == Wiring.AspNetCoreNative)
        {
            AppContext.SetSwitch(NativeTags, false);
        }
        try
        {
            var (requests, levee) = await Exported(wiring, wiring == Wiring.ReplacedByOpenTelemetry ? elsewhere : null);

            string[] callers = [Token, Host, Agent, Address, Scheme, "ada"];
            Assert.All(requests.Concat(levee), s => Assert.All(callers, c =>
            {
                Assert.All(s.Tags, t => Assert.DoesNotContain(c, t.Value, StringComparison.Ordinal));
                Assert.DoesNotContain(c, s.Name, StringComparison.Ordinal);
                Assert.DoesNotContain(c, s.Status ?? "", StringComparison.Ordinal);
            }));
            Assert.All(requests, s => Assert.Empty(s.Tags.Keys.Except(Kept)));
            // What isn't the caller's stays. ASP.NET Core's own tags are only those it knows as a request starts.
            string[] always = wiring == Wiring.AspNetCoreNative
                ? ["http.request.method"]
                : ["http.request.method", "http.response.status_code", "network.protocol.version"];
            Assert.All(requests, s => Assert.All(always, k => Assert.True(s.Tags.ContainsKey(k), k)));
            // But the caller's own scheme.
            Assert.Single(requests, s => !s.Tags.ContainsKey("url.scheme"));
            Assert.Equal(wiring != Wiring.AspNetCoreNative, requests.Any(s => s.Tags.ContainsKey("error.type")));
            string[] paths = wiring switch
            {
                // ASP.NET Core names no route of its own: with nothing to name, there's no path.
                Wiring.AspNetCoreNative => [],
                Wiring.NoLeveeRoutes => ["/error", "/locked/{token}", "/shared/{token}", "/shared/{token}"],
                _ => ["/error", "/locked/{token}", "/ops/{name}", "/ops/{name}/events", "/shared/{token}", "/shared/{token}"],
            };
            Assert.Equal(paths, requests.Select(s => s.Tags.GetValueOrDefault("url.path")).OfType<string>().Order(StringComparer.Ordinal));
            if (wiring != Wiring.NoLeveeRoutes)
            {
                Assert.Contains(levee, s => s.Name == "probe.echo");
            }
        }
        finally
        {
            Sdk.SetDefaultTextMapPropagator(propagator);
            if (native is { } before)
            {
                AppContext.SetSwitch(NativeTags, before);
            }
            else if (wiring == Wiring.AspNetCoreNative)
            {
                // Unset reads as suppressed.
                AppContext.SetSwitch(NativeTags, true);
            }
        }
    }

    [Fact]
    public async Task Without_an_exporter_a_request_has_no_span()
    {
        var ct = TestContext.Current.CancellationToken;
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        // A logger makes ASP.NET Core start a span of its own, listened to or not.
        builder.Logging.ClearProviders();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, TestAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration);
        await using var app = builder.Build();
        Activity? during = new("unset");
        app.MapGet("/shared/{token}", (string token) => during = Activity.Current);
        await app.StartAsync(ct);
        using var http = app.GetTestClient();

        (await http.GetAsync(new Uri($"/shared/{Token}", UriKind.Relative), ct)).Dispose();

        Assert.Null(during);
        await app.StopAsync(ct);
    }

    private const string NativeTags = "Microsoft.AspNetCore.Hosting.SuppressActivityOpenTelemetryData";

    private static async Task<(List<Span> Requests, List<Span> Levee)> Exported(Wiring wiring, ActivityTraceId? replacedBy)
    {
        // The source is the process's: the trace tells this host's requests from another test's still ending.
        var trace = ActivityTraceId.CreateRandom();
        var ours = replacedBy ?? trace;
        var ct = TestContext.Current.CancellationToken;
        var exported = new ConcurrentQueue<Span>();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer(o => o.BaseAddress = new Uri($"http://{Host}/"));
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, TestAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration);
        builder.Services.AddOpenTelemetry().WithTracing(t =>
        {
            t.AddSource(LeveeTelemetry.ActivitySourceName);
            // What the instrumentation records when asked, as an agent following its docs would ask.
            _ = wiring == Wiring.AspNetCoreNative ? t.AddSource("Microsoft.AspNetCore") : t.AddAspNetCoreInstrumentation(o =>
            {
                o.EnrichWithHttpRequest = (span, request) => span.SetTag("http.request.header.user_agent", request.Headers.UserAgent.ToString());
                o.EnrichWithHttpResponse = (span, response) => span
                    .SetTag("client.address", response.HttpContext.Connection.RemoteIpAddress?.ToString())
                    .SetTag("network.peer.address", response.HttpContext.Connection.RemoteIpAddress?.ToString());
            });
            t.AddProcessor(new SimpleActivityExportProcessor(new Collected(exported)));
        });
        await using var app = builder.Build();
        // A proxy's forwarded address, as UseForwardedHeaders sets it.
        app.Use((http, next) =>
        {
            http.Connection.RemoteIpAddress = IPAddress.Parse(Address);
            return next(http);
        });
        // Answers before the route runs.
        app.Use((http, next) => http.Request.Path.StartsWithSegments("/locked", StringComparison.Ordinal)
            ? Task.FromResult(http.Response.StatusCode = StatusCodes.Status401Unauthorized)
            : next(http));
        // A failure is answered again, as /error: the span names the route that answered it.
        app.UseExceptionHandler("/error");
        if (wiring != Wiring.NoLeveeRoutes)
        {
            app.MapLeveeOperations(_ => new Member("ada", "acme", Admin: true));
        }
        // A Projection's link: the token is the caller's credential. The app's own tag on the request's span is held too.
        app.MapGet("/shared/{token}", (string token) =>
        {
            Activity.Current?.SetTag("enduser.id", "ada");
            return Results.Ok();
        });
        app.MapGet("/locked/{token}", (string token) => Results.Ok());
        app.MapGet("/fails/{token}", string (string token) =>
        {
            Activity.Current?.SetStatus(ActivityStatusCode.Error, $"A bug, on {token}.");
            throw new InvalidOperationException($"A bug, on {token}.");
        });
        app.MapGet("/error", () => Results.Problem());
        await app.StartAsync(ct);
        using var http = app.GetTestClient();

        var sent = new List<HttpRequestMessage>
        {
            new(HttpMethod.Get, $"/shared/{Token}?ref={Token}"),
            new(HttpMethod.Get, $"/locked/{Token}"),
            new(HttpMethod.Get, $"/fails/{Token}"),
            new(HttpMethod.Get, $"/nowhere/{Token}"),
            // A method HTTP doesn't know is the caller's text: the instrumentation keeps it as http.request.method_original.
            new(new HttpMethod(Token), "/shared/x"),
            // A scheme of the caller's own, as Kestrel takes one over HTTP/2 with AllowAlternateSchemes.
            new(HttpMethod.Get, new Uri($"{Scheme}://{Host}/shared/x")),
        };
        if (wiring != Wiring.NoLeveeRoutes)
        {
            sent.Add(new(HttpMethod.Post, "/ops/probe.echo") { Content = new StringContent($$"""{"text":"{{Token}}"}""", System.Text.Encoding.UTF8, "application/json") });
            sent.Add(new(HttpMethod.Get, "/ops/probe.ticks/events?input=" + Uri.EscapeDataString("""{"count":1}""") + $"&ref={Token}"));
        }
        foreach (var request in sent)
        {
            using (request)
            {
                request.Headers.Add("traceparent", $"00-{trace}-00f067aa0ba902b7-01");
                request.Headers.UserAgent.ParseAdd(Agent);
                (await http.SendAsync(request, ct)).Dispose();
            }
        }

        var deadline = DateTime.UtcNow.AddSeconds(10);
        List<Span> requests;
        while ((requests = [.. exported.Where(s => s.Source == "Microsoft.AspNetCore" && s.Trace == ours)]).Count < sent.Count)
        {
            Assert.True(DateTime.UtcNow < deadline, $"{requests.Count} of {sent.Count} requests ended.");
            await Task.Delay(20, ct);
        }
        await app.StopAsync(ct);
        return (requests, [.. exported.Where(s => s.Source == LeveeTelemetry.ActivitySourceName && s.Trace == ours)]);
    }

    /// <summary>A span as it was exported: what an exporter read then, whatever changed on the activity after.</summary>
    private sealed record Span(string Source, string Name, ActivityTraceId Trace, Dictionary<string, string> Tags, string? Status);

    private sealed class Collected(ConcurrentQueue<Span> into) : BaseExporter<Activity>
    {
        public override ExportResult Export(in Batch<Activity> batch)
        {
            foreach (var span in batch)
            {
                into.Enqueue(new Span(span.Source.Name, span.DisplayName, span.TraceId,
                    span.TagObjects.ToDictionary(t => t.Key, t => t.Value?.ToString() ?? "", StringComparer.Ordinal), span.StatusDescription));
            }
            return ExportResult.Success;
        }
    }

    private sealed class ElsewhereParent(ActivityTraceId trace) : TextMapPropagator
    {
        public override ISet<string> Fields { get; } = new HashSet<string>();

        public override PropagationContext Extract<T>(PropagationContext context, T carrier, Func<T, string, IEnumerable<string>?> getter) =>
            new(new ActivityContext(trace, ActivitySpanId.CreateRandom(), ActivityTraceFlags.Recorded), default);

        public override void Inject<T>(PropagationContext context, T carrier, Action<T, string, string> setter)
        {
        }
    }
}
