using System.Collections.Concurrent;
using System.Net;
using Levee.Client;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace Levee.Web.Tests.Browser;

/// <summary>
/// Playwright's three engines, each launched once, the first time a test asks for it. One that isn't installed skips its
/// tests, saying how to install it; where <c>LEVEE_BROWSERS=required</c> (CI), it fails them. So does one whose clicks
/// don't land where they're sent (<see cref="MisclickedAsync"/>), and a sample that couldn't be built (no Node.js or pnpm).
/// </summary>
public sealed class Browsers : IAsyncLifetime
{
    public static TheoryData<string> Engines { get; } = new("chromium", "firefox", "webkit");

    internal static bool Required => Environment.GetEnvironmentVariable("LEVEE_BROWSERS") == "required";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, IBrowser> _launched = [];
    private readonly Dictionary<string, string?> _misclicked = [];
    private IPlaywright? _playwright;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async Task<IBrowser> LaunchAsync(string engine)
    {
        await _gate.WaitAsync();
        try
        {
            _playwright ??= await Playwright.CreateAsync();
            if (!_launched.TryGetValue(engine, out var browser))
            {
                browser = await _playwright[engine].LaunchAsync();
                _misclicked[engine] = await MisclickedAsync(browser);
                _launched[engine] = browser;
            }
            if (_misclicked[engine] is { } landed)
            {
                var why = $"Playwright's {engine} delivers a click sent to (200,100) at ({landed}), on a blank page: its input is mis-mapped on this "
                    + "machine, so every click misses and fails as \"<html> intercepts pointer events\", whatever the page does. It's the harness, not the "
                    + "page. Seen in WebKit on macOS, which maps its off-screen headless window's points through the screen configuration it reads at "
                    + "launch, wrong once the display has been off a while, unattended. Fix: wake the display (`caffeinate -u -t 1`) and run again.";
                if (Required)
                {
                    Assert.Fail(why);
                }
                Assert.Skip(why);
            }
            return browser;
        }
        catch (PlaywrightException e) when (!Required && e.Message.Contains("Executable doesn't exist", StringComparison.Ordinal))
        {
            Assert.Skip($"Playwright's {engine} isn't installed here. Install it with `pwsh {Path.Combine(AppContext.BaseDirectory, "playwright.ps1")} install {engine}` "
                + "(and --with-deps on Linux); CI installs every engine and sets LEVEE_BROWSERS=required, so one missing fails there.");
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Where a click sent to (200,100) lands, or null where it lands there.</summary>
    private static async Task<string?> MisclickedAsync(IBrowser browser)
    {
        var page = await browser.NewPageAsync();
        try
        {
            await page.EvaluateAsync("""
                () => { window.landed = new Promise(heard => addEventListener('mousedown', e => heard(`${e.clientX},${e.clientY}`), { once: true })); }
                """);
            await page.Mouse.ClickAsync(200, 100);
            var landed = await page.EvaluateAsync<string>("() => Promise.race([window.landed, new Promise(none => setTimeout(() => none('nowhere'), 2000))])");
            return landed == "200,100" ? null : landed;
        }
        finally
        {
            await page.Context.CloseAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var browser in _launched.Values)
        {
            await browser.CloseAsync();
        }
        _playwright?.Dispose();
        _gate.Dispose();
    }
}

/// <summary>
/// The sample web served over HTTP by Kestrel on a free port, its platform a <see cref="BrowserPlatform"/>, and a page of
/// one engine open on it: everything the page threw or logged as an error, and every request it made.
/// </summary>
internal sealed class SamplePage : IAsyncDisposable
{
    private readonly WebApplicationFactory<Program> _web;
    private readonly IBrowserContext _context;

    private SamplePage(WebApplicationFactory<Program> web, IBrowserContext context, IPage page, BrowserPlatform platform)
    {
        _web = web;
        _context = context;
        Page = page;
        Platform = platform;
        page.PageError += (_, error) => Thrown.Enqueue(error);
        page.Console += (_, message) =>
        {
            if (message.Type == "error")
            {
                Logged.Enqueue(message.Text);
            }
        };
        page.Request += (_, request) => Requests.Enqueue($"{request.Method} {new Uri(request.Url).PathAndQuery}");
    }

    public IPage Page { get; }

    public BrowserPlatform Platform { get; }

    /// <summary>What the page threw, or rejected with nothing to hear it.</summary>
    public ConcurrentQueue<string> Thrown { get; } = [];

    /// <summary>What the page, or the browser of it, logged as an error.</summary>
    public ConcurrentQueue<string> Logged { get; } = [];

    /// <summary>Each request it made, its method and path.</summary>
    public ConcurrentQueue<string> Requests { get; } = [];

    public static async Task<SamplePage> OpenAsync(BuiltSample built, Browsers browsers, string engine, BrowserPlatform? platform = null,
        Action<LeveeWebOptions>? options = null)
    {
        if (built.Skipped is { } why)
        {
            if (Browsers.Required)
            {
                Assert.Fail(why);
            }
            Assert.Skip(why);
        }
        var browser = await browsers.LaunchAsync(engine);
        platform ??= new BrowserPlatform();
        var web = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment("Production");
            host.ConfigureTestServices(services =>
            {
                services.AddHttpClient(nameof(LeveeClient)).ConfigurePrimaryHttpMessageHandler(() => platform);
                if (options is not null)
                {
                    services.Configure(options);
                }
            });
        });
        web.UseKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        web.StartServer();
        var address = web.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        var context = await browser.NewContextAsync(new() { BaseURL = address });
        return new SamplePage(web, context, await context.NewPageAsync(), platform);
    }

    public async ValueTask DisposeAsync()
    {
        await _context.CloseAsync();
        Platform.Close();
        await _web.DisposeAsync();
    }
}
