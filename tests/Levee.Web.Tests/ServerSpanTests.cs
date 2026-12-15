using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.Web.Tests;

/// <summary>
/// A web's request spans, as an exporter made after it reads them: held to the route and how the request ended, as the
/// Host's are, never who sent it. This process composes no Host, so nothing but the web made the listener that holds them.
/// </summary>
public sealed class ServerSpanTests
{
    private const string Agent = "Mozilla/5.0 (ada-web-spans)";
    private const string Address = "203.0.113.9";

    [Fact]
    public async Task A_webs_request_span_keeps_no_address_or_user_agent()
    {
        var ct = TestContext.Current.CancellationToken;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddAppSignIn();
        builder.Services.AddLeveeWeb();
        await using var web = builder.Build();
        var trace = ActivityTraceId.CreateRandom();
        var exported = new ConcurrentQueue<Activity>();
        // Made after the web, as the container makes an exporter: told a span stopped after the web's listener is.
        using var exporter = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "Microsoft.AspNetCore",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a =>
            {
                if (a.GetCustomProperty("probe") is ActivityTraceId probe && probe == trace)
                {
                    exported.Enqueue(a);
                }
            },
        };
        ActivitySource.AddActivityListener(exporter);
        // What an instrumentation's enrichment adds, as an agent following its docs would ask.
        web.Use((http, next) =>
        {
            http.Connection.RemoteIpAddress = IPAddress.Parse(Address);
            Activity.Current?.SetTag("client.address", Address).SetTag("user_agent.original", http.Request.Headers.UserAgent.ToString());
            Activity.Current?.SetCustomProperty("probe", trace);
            return next(http);
        });
        web.MapGet("/board/{id}", (string id) => Results.Ok());
        await web.StartAsync(ct);
        using var http = web.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/board/7");
        request.Headers.UserAgent.ParseAdd(Agent);

        using var response = await http.SendAsync(request, ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // The span stops as the request's pipeline unwinds, which may be after the client has its answer.
        for (var waited = 0; exported.IsEmpty && waited < 100; waited++)
        {
            await Task.Delay(20, ct);
        }
        var span = Assert.Single(exported, s => s.Kind == ActivityKind.Server);
        Assert.All(span.TagObjects, t => Assert.DoesNotContain(Address, t.Value?.ToString() ?? "", StringComparison.Ordinal));
        Assert.All(span.TagObjects, t => Assert.DoesNotContain("ada-web-spans", t.Value?.ToString() ?? "", StringComparison.Ordinal));
        Assert.DoesNotContain(span.TagObjects, t => t.Key is "client.address" or "user_agent.original");
    }
}
