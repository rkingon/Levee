using System.Net;
using System.Text;
using Levee.Client;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Web.Tests;

/// <summary>
/// A platform on the wire, answering what each test gives it, and keeping what it was sent. It answers late, as a platform
/// does: one that answered at once would hide a component rendering before its load ended.
/// </summary>
internal sealed class FakePlatform(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
{
    public List<HttpRequestMessage> Sent { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Sent.Add(request);
        await Task.Delay(5, cancellationToken);
        return answer(request);
    }

    public static HttpResponseMessage Events(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/event-stream") };

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, status == HttpStatusCode.OK ? "application/json" : "application/problem+json") };

    /// <summary>A failure as the platform writes it.</summary>
    public static string Problem(Error error) => System.Text.Json.JsonSerializer.Serialize(ProblemView.From(error, "trace-1"), LeveeJson.Options);

    public static HttpResponseMessage Refused(Error error) =>
        new((HttpStatusCode)ProblemView.From(error, "trace-1").Status) { Content = new StringContent(Problem(error), Encoding.UTF8, "application/problem+json") };

    public LeveeClient Client(OperationCatalog catalog) =>
        new(new HttpClient(this) { BaseAddress = new Uri("http://platform") }, catalog, new LeveeClientOptions { Retries = 0 });
}

internal static class Http
{
    /// <summary>A request as a web's endpoint sees it, its response written to memory.</summary>
    public static DefaultHttpContext Context(bool htmx = false, Action<IServiceCollection>? services = null)
    {
        var collection = new ServiceCollection().AddLogging();
        services?.Invoke(collection);
        var http = new DefaultHttpContext { RequestServices = collection.BuildServiceProvider() };
        http.Features.Set<Microsoft.AspNetCore.Http.Features.IHttpResponseFeature>(new Startable());
        http.Response.Body = new MemoryStream();
        if (htmx)
        {
            http.Request.Headers["HX-Request"] = "true";
        }
        return http;
    }

    /// <summary>The response's headers going out: what registered to run then runs.</summary>
    public static Task StartAsync(HttpContext http) => ((Startable)http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseFeature>()!).StartAsync();

    public static string Body(HttpContext http)
    {
        http.Response.Body.Position = 0;
        return new StreamReader(http.Response.Body).ReadToEnd();
    }
}

/// <summary>DefaultHttpContext's response forgets what's registered to run as it starts; this one keeps it.</summary>
internal sealed class Startable : Microsoft.AspNetCore.Http.Features.HttpResponseFeature
{
    private readonly List<(Func<object, Task> Callback, object State)> _starting = [];

    public override void OnStarting(Func<object, Task> callback, object state) => _starting.Add((callback, state));

    public async Task StartAsync()
    {
        foreach (var (callback, state) in Enumerable.Reverse(_starting))
        {
            await callback(state);
        }
        _starting.Clear();
    }
}
