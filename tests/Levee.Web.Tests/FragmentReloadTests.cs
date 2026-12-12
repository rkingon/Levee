using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Metadata;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.Web.Tests;

/// <summary>
/// A fragment added or changed as the web runs (a hot reload under dotnet watch) is mapped the way the start maps it,
/// without a restart; one the start would refuse is logged and maps nothing, the fragments before it answering on.
/// </summary>
public sealed class FragmentReloadTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly List<Type> _fragments = [typeof(Listed)];

    private readonly Logged _logged = new();

    // In place of _fragments where a test pauses the listing a remap reads.
    private Func<IEnumerable<Type>>? _listing;

    private WebApplication? _web;

    public async ValueTask DisposeAsync()
    {
        if (_web is not null)
        {
            await _web.DisposeAsync();
        }
    }

    private async Task<(HttpClient Client, FragmentSource Source)> WebAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = "Levee.Web.Tests" });
        builder.WebHost.UseTestServer();
        builder.Services.AddRazorComponents();
        builder.Logging.AddProvider(_logged);
        _web = builder.Build();
        var source = FragmentEndpoints.Map(_web, () => _listing?.Invoke() ?? [.. _fragments]);
        await _web.StartAsync(Ct);
        return (_web.GetTestClient(), source);
    }

    private static async Task<(int Status, string Body)> PostAsync(HttpClient web, string path)
    {
        using var posted = await web.PostAsync(path, new FormUrlEncodedContent([new("note", "hi")]), Ct);
        return ((int)posted.StatusCode, await posted.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_fragment_added_as_the_web_runs_answers_once_the_fragments_are_mapped_again()
    {
        var (web, source) = await WebAsync();
        var before = await PostAsync(web, "/acme/added");

        _fragments.Add(typeof(Added));
        source.Remap();

        Assert.Equal(404, before.Status);
        Assert.Equal((200, "added acme: hi"), await PostAsync(web, "/acme/added"));
        Assert.Equal("listed acme", await web.GetStringAsync("/acme/listed", Ct));
    }

    [Fact]
    public async Task Each_change_as_the_web_runs_is_mapped_in_turn()
    {
        var (web, source) = await WebAsync();
        Assert.Equal("listed acme", await web.GetStringAsync("/acme/listed", Ct));

        _fragments.Add(typeof(Added));
        source.Remap();
        var added = await PostAsync(web, "/acme/added");
        _fragments.Remove(typeof(Listed));
        source.Remap();

        Assert.Equal((200, "added acme: hi"), added);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await web.GetAsync("/acme/listed", Ct)).StatusCode);
        Assert.Equal((200, "added acme: hi"), await PostAsync(web, "/acme/added"));
    }

    [Fact]
    public async Task A_change_the_start_would_refuse_is_logged_and_leaves_the_last_mapping_until_one_it_accepts()
    {
        var (web, source) = await WebAsync();

        _fragments.Add(typeof(Added));
        _fragments.Add(typeof(Unmapped<int>.Unbound));
        source.Remap();
        var refused = await PostAsync(web, "/acme/added");
        var kept = await web.GetStringAsync("/acme/listed", Ct);
        _fragments.Remove(typeof(Unmapped<int>.Unbound));
        source.Remap();

        Assert.Equal(404, refused.Status);
        Assert.Equal("listed acme", kept);
        var refusal = Assert.Single(_logged.Errors);
        Assert.Contains("whose route names {team}, but the component has no [Parameter] of that name", refusal, StringComparison.Ordinal);
        Assert.Contains("Fix: ", refusal, StringComparison.Ordinal);
        Assert.Equal((200, "added acme: hi"), await PostAsync(web, "/acme/added"));
    }

    [Fact]
    public async Task A_source_disposed_maps_nothing_more_and_still_answers_routing()
    {
        var (web, source) = await WebAsync();

        source.Dispose();
        _fragments.Add(typeof(Added));
        source.Remap();

        Assert.Equal(404, (await PostAsync(web, "/acme/added")).Status);
        Assert.False(source.GetChangeToken().HasChanged);
        Assert.Equal("listed acme", await web.GetStringAsync("/acme/listed", Ct));
    }

    /// <summary>A hot reload already mapping as the web stops finishes first; the disposal waits on it, and nothing maps after.</summary>
    [Fact]
    public async Task A_disposal_during_a_remap_waits_for_it_and_none_follows()
    {
        var (web, source) = await WebAsync();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        _fragments.Add(typeof(Added));
        _listing = () =>
        {
            entered.Set();
            release.Wait(Ct);
            return [.. _fragments];
        };

        var remapping = Task.Run(source.Remap, Ct);
        entered.Wait(Ct);
        var disposing = Task.Run(source.Dispose, Ct);
        var waited = await Task.WhenAny(disposing, Task.Delay(200, Ct)) != disposing;
        release.Set();
        await Task.WhenAll(remapping, disposing);
        _listing = null;
        _fragments.Remove(typeof(Added));
        source.Remap();

        Assert.True(waited);
        Assert.Equal((200, "added acme: hi"), await PostAsync(web, "/acme/added"));
    }

    /// <summary>The runtime calls a static UpdateApplication(Type[]) on each type the assembly names after a hot reload.</summary>
    [Fact]
    public void A_hot_reload_reaches_the_fragments()
    {
        var handler = Assert.Single(typeof(FragmentSource).Assembly.GetCustomAttributes<MetadataUpdateHandlerAttribute>()).HandlerType;

        Assert.Equal(typeof(FragmentSource), handler);
        Assert.NotNull(handler.GetMethod("UpdateApplication", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, [typeof(Type[])]));
    }

    [Fragment("/{tenant}/listed")]
    private sealed class Listed : ComponentBase
    {
        [Parameter] public string Tenant { get; set; } = "";

        protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddMarkupContent(0, $"listed {Tenant}");
    }

    [Fragment("/{tenant}/added", Method = FragmentMethod.Post)]
    private sealed class Added : ComponentBase
    {
        [Parameter] public string Tenant { get; set; } = "";

        [Parameter] public string? Note { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddMarkupContent(0, $"added {Tenant}: {Note}");
    }

    /// <summary>Inside a generic class, so no test that maps this assembly's fragments maps it.</summary>
    private static class Unmapped<T>
    {
        [Fragment("/{tenant}/{team}/unbound")]
        public sealed class Unbound : ComponentBase
        {
            [Parameter] public string Tenant { get; set; } = "";
        }
    }

    private sealed class Logged : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<string> _errors = new();

        public IReadOnlyList<string> Errors => [.. _errors];

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
            {
                _errors.Enqueue(formatter(state, exception));
            }
        }

        public void Dispose()
        {
        }
    }
}
