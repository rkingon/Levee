using System.Collections.Concurrent;
using System.Diagnostics;
using Levee.AspNetCore;
using Levee.Generated;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Trace;

namespace Levee.Tests;

/// <summary>
/// What an exporter wired as the docs and the scaffold wire it (OpenTelemetry's SDK and its ASP.NET Core instrumentation)
/// ships for a host that maps Levee: the route each request matched, never a value its path or query carried.
/// </summary>
public sealed class ServerSpanTests
{
    private const string Token = "tok_7f3a9c1e";
    private const string Host = "server-spans";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task No_exported_span_holds_a_value_a_request_carried_in_its_path_or_query(bool exporterBuiltFirst)
    {
        var exported = new ConcurrentQueue<Activity>();
        var builder = WebApplication.CreateBuilder();
        // ActivitySource is the process's: the address tells this host's requests from other tests' running beside it.
        builder.WebHost.UseTestServer(o => o.BaseAddress = new Uri($"http://{Host}/"));
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, TestAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration);
        builder.Services.AddOpenTelemetry().WithTracing(t => t
            .AddSource(LeveeTelemetry.ActivitySourceName)
            .AddAspNetCoreInstrumentation()
            .AddProcessor(new SimpleActivityExportProcessor(new Collected(exported))));
        await using var app = builder.Build();
        if (exporterBuiltFirst)
        {
            app.Services.GetRequiredService<TracerProvider>();
        }
        // A middleware that answers before the route runs: its request's span is still held to the route.
        app.Use((http, next) => http.Request.Path.StartsWithSegments("/locked", StringComparison.Ordinal)
            ? Task.FromResult(http.Response.StatusCode = StatusCodes.Status401Unauthorized)
            : next(http));
        app.MapLeveeOperations(_ => new Member("ada", "acme", Admin: true));
        // A Projection's link: the token is the caller's credential.
        app.MapGet("/status/{token}", (string token) => Results.Ok());
        app.MapGet("/locked/{token}", (string token) => Results.Ok());
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var http = app.GetTestClient();
        var ct = TestContext.Current.CancellationToken;

        (await http.GetAsync(new Uri($"/status/{Token}?ref={Token}", UriKind.Relative), ct)).Dispose();
        (await http.GetAsync(new Uri($"/locked/{Token}", UriKind.Relative), ct)).Dispose();
        (await http.GetAsync(new Uri($"/nowhere/{Token}", UriKind.Relative), ct)).Dispose();
        (await http.PostAsync(new Uri("/ops/probe.echo", UriKind.Relative), new StringContent($$"""{"text":"{{Token}}"}""", System.Text.Encoding.UTF8, "application/json"), ct)).Dispose();
        (await http.GetAsync(new Uri("/ops/probe.ticks/events?input=" + Uri.EscapeDataString("""{"count":1}""") + $"&ref={Token}", UriKind.Relative), ct)).Dispose();

        var deadline = DateTime.UtcNow.AddSeconds(10);
        List<Activity> requests;
        while ((requests = [.. exported.Where(s => s.Source.Name == "Microsoft.AspNetCore" && s.GetTagItem("server.address") is Host)]).Count < 5)
        {
            Assert.True(DateTime.UtcNow < deadline, $"{requests.Count} requests ended.");
            await Task.Delay(20, ct);
        }
        await app.StopAsync(ct);
        var ours = requests.Select(r => r.TraceId).ToHashSet();

        foreach (var span in exported.Where(s => ours.Contains(s.TraceId)))
        {
            Assert.DoesNotContain(Token, span.DisplayName, StringComparison.Ordinal);
            Assert.All(span.TagObjects, t => Assert.DoesNotContain(Token, t.Value?.ToString() ?? "", StringComparison.Ordinal));
        }
        Assert.All(requests, s => Assert.Null(s.GetTagItem("url.query")));
        Assert.Equal(["/locked/{token}", "/ops/{name}", "/ops/{name}/events", "/status/{token}"],
            requests.Select(s => s.GetTagItem("url.path") as string).OfType<string>().Order(StringComparer.Ordinal));
        // No route matched: nothing says where it was going.
        Assert.Null(Assert.Single(requests, s => s.GetTagItem("http.response.status_code") is 404).GetTagItem("url.path"));
        // What isn't the caller's stays: the request's own conventions, and Levee's span beneath it.
        Assert.All(requests, s => Assert.NotNull(s.GetTagItem("http.request.method")));
        Assert.Contains(exported, s => ours.Contains(s.TraceId) && s.Source.Name == LeveeTelemetry.ActivitySourceName && s.DisplayName == "probe.echo");
    }

    private sealed class Collected(ConcurrentQueue<Activity> into) : BaseExporter<Activity>
    {
        public override ExportResult Export(in Batch<Activity> batch)
        {
            foreach (var span in batch)
            {
                into.Enqueue(span);
            }
            return ExportResult.Success;
        }
    }
}
