using System.Collections.Frozen;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Levee.Cli;

/// <summary>
/// The collector in a browser: one page and its files, compiled into the tool, behind the run's token as every route is,
/// and reading nothing the CLI can't. A delivery's HTML is served apart, inert, for the page's sandboxed frame alone.
/// </summary>
internal static class DevUi
{
    /// <summary>
    /// Mermaid's SVG carries its own &lt;style&gt;, hence inline styles; scripts only the tool's own files, so a value shown
    /// is never run, and nothing leaves for another origin.
    /// </summary>
    internal const string PagePolicy = "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; "
        + "frame-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    /// <summary>A delivery's HTML: no script, no request out, no form, its own opaque origin, framed only by the page.</summary>
    internal const string SendPolicy = "sandbox; default-src 'none'; style-src 'unsafe-inline'; img-src data:; font-src data:; base-uri 'none'; form-action 'none'; "
        + "frame-ancestors 'self'";

    private static readonly FrozenDictionary<string, string> Types = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["app.js"] = "text/javascript; charset=utf-8",
        ["app.css"] = "text/css; charset=utf-8",
        ["mermaid.min.js"] = "text/javascript; charset=utf-8",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly Lazy<FrozenDictionary<string, byte[]>> Files = new(() =>
        Types.Keys.Append("index.html").ToFrozenDictionary(f => f, Read, StringComparer.Ordinal));

    public static void Map(IEndpointRouteBuilder routes, DevCollector collector)
    {
        routes.MapGet("/", (HttpContext http) =>
        {
            http.Response.Headers.ContentSecurityPolicy = PagePolicy;
            return Results.Bytes(Files.Value["index.html"], "text/html; charset=utf-8");
        });
        routes.MapGet("/ui/{file}", (string file) => Types.TryGetValue(file, out var type)
            ? Results.Bytes(Files.Value[file], type)
            : Results.Json(new { message = $"The UI has no file {file}." }, DevJson.Served, statusCode: StatusCodes.Status404NotFound));
        routes.MapGet("/sends/{id}/html", (HttpContext http, string id) =>
        {
            if (collector.Sends.Find(s => s.Id == id)?.Listed().Html is not { } html)
            {
                return Results.Json(new { message = $"No send {id} with an HTML body the inbox shows is in the collector's last {collector.Sends.Capacity}." }, DevJson.Served,
                    statusCode: StatusCodes.Status404NotFound);
            }
            http.Response.Headers.ContentSecurityPolicy = SendPolicy;
            http.Response.Headers.XFrameOptions = "SAMEORIGIN";
            return Results.Text(html, "text/html; charset=utf-8");
        });
    }

    private static byte[] Read(string file)
    {
        using var stream = typeof(DevUi).Assembly.GetManifestResourceStream($"Levee.Cli.ui/{file}")
            ?? throw new InvalidOperationException($"The tool was built without its UI's {file}.");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }
}
