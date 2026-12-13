using System.Net;
using Levee.Web.Vite;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Levee.Web.Tests;

/// <summary>What the web's host forwards to Vite in Development.</summary>
public sealed class ViteProxyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_request_reaches_vite_without_its_cookies_and_with_its_other_headers()
    {
        // Vite's stand-in: what it was sent, answered back.
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var vite = builder.Build();
        vite.Run(http => http.Response.WriteAsync($"cookie={http.Request.Headers.Cookie.Count};accept={http.Request.Headers.Accept}", Ct));
        await vite.StartAsync(Ct);
        var port = new Uri(vite.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()).Port;
        using var proxy = new ViteProxy(new ViteEndpoint(Options.Create(new LeveeWebOptions { VitePort = port })));
        var http = new DefaultHttpContext();
        http.Request.Method = "GET";
        http.Request.Path = "/@vite/client";
        http.Request.Headers.Cookie = string.Concat(Enumerable.Repeat("chunk=" + new string('x', 4000) + "; ", 20));
        http.Request.Headers.Accept = "text/javascript";
        var body = new MemoryStream();
        http.Response.Body = body;

        await proxy.ForwardAsync(http);

        Assert.Equal((int)HttpStatusCode.OK, http.Response.StatusCode);
        Assert.Equal("cookie=0;accept=text/javascript", System.Text.Encoding.UTF8.GetString(body.ToArray()));
        await vite.StopAsync(Ct);
    }
}
