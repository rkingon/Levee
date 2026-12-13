using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Metadata;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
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
        builder.Services.Configure<RouteOptions>(o =>
        {
            o.SetParameterPolicy<Even>("even");
            o.SetParameterPolicy<Unmade>("unmade");
        });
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

    /// <summary>
    /// Routing makes a route's constraints only as it builds its matcher, once the endpoints are published: refused there,
    /// the endpoints would be the change's and the matcher the last one's.
    /// </summary>
    [Theory]
    [InlineData(typeof(Unmapped<int>.Unknown), "The constraint reference 'nosuch' could not be resolved")]
    [InlineData(typeof(Unmapped<int>.Misargued), "MinRouteConstraint")]
    [InlineData(typeof(Unmapped<int>.Malformed), "There is an incomplete parameter in the route template")]
    [InlineData(typeof(Unmapped<int>.Unmakeable), "Unmade")]
    [InlineData(typeof(Unmapped<int>.Unparsed), "Not enough )'s")]
    public async Task A_route_routing_refuses_is_logged_and_the_last_mapping_serves_until_a_save_fixes_it(Type refused, string reason)
    {
        var (web, source) = await WebAsync();
        var before = await web.GetStringAsync("/acme/listed", Ct);
        var token = source.GetChangeToken();

        _fragments.Add(refused);
        source.Remap();
        var kept = await web.GetStringAsync("/acme/listed", Ct);
        var published = token.HasChanged;
        _fragments.Remove(refused);
        _fragments.Add(typeof(Unmapped<int>.Checked));
        source.Remap();

        Assert.Equal("listed acme", before);
        Assert.False(published);
        Assert.Equal("listed acme", kept);
        var refusal = Assert.Single(_logged.Errors);
        Assert.Contains($"{refused.FullName} is a fragment", refusal, StringComparison.Ordinal);
        Assert.Contains(reason, refusal, StringComparison.Ordinal);
        Assert.Contains("Fix: ", refusal, StringComparison.Ordinal);
        Assert.Equal("checked acme 8", await web.GetStringAsync("/acme/8/checked", Ct));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await web.GetAsync("/acme/7/checked", Ct)).StatusCode);
        Assert.Equal("listed acme", await web.GetStringAsync("/acme/listed", Ct));
    }

    [Fact]
    public async Task A_route_routing_refuses_is_refused_as_the_web_starts()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = "Levee.Web.Tests" });
        builder.WebHost.UseTestServer();
        builder.Services.AddRazorComponents();
        _web = builder.Build();

        var refused = Assert.Throws<InvalidOperationException>(() => FragmentEndpoints.Map(_web, [typeof(Unmapped<int>.Unknown)]));

        Assert.StartsWith($"{typeof(Unmapped<int>.Unknown).FullName} is a fragment ([Fragment(\"/{{tenant}}/{{id:nosuch}}/checked\")]) whose route ASP.NET's routing refuses",
            refused.Message, StringComparison.Ordinal);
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

        // Each way routing refuses a route, and the save that fixes them.
        [Fragment("/{tenant}/{id:nosuch}/checked")]
        public sealed class Unknown : Checked;

        [Fragment("/{tenant}/{id:min(1,2)}/checked")]
        public sealed class Misargued : Checked;

        [Fragment("/{tenant}/{id/checked")]
        public sealed class Malformed : Checked;

        [Fragment("/{tenant}/{id:unmade}/checked")]
        public sealed class Unmakeable : Checked;

        // Beside /{tenant}/listed, whose literal the matcher tries the regex on as it's built, in the characters the build
        // takes in a route; its parameters its own, as the route binds them, so nothing else refuses it first.
        [Fragment("/{tenant}/{id:regex((a)}/checked")]
        public sealed class Unparsed : ComponentBase
        {
            [Parameter] public string Tenant { get; set; } = "";

            [Parameter] public string Id { get; set; } = "";
        }

        // A constraint of the app's own, registered with routing.
        [Fragment("/{tenant}/{id:even}/checked")]
        public class Checked : ComponentBase
        {
            [Parameter] public string Tenant { get; set; } = "";

            [Parameter] public int Id { get; set; }

            protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddMarkupContent(0, $"checked {Tenant} {Id}");
        }
    }

    private sealed class Even : IRouteConstraint
    {
        public bool Match(HttpContext? httpContext, IRouter? route, string routeKey, RouteValueDictionary values, RouteDirection routeDirection) =>
            int.TryParse(values[routeKey]?.ToString(), out var number) && number % 2 == 0;
    }

    private sealed class Unmade : IRouteConstraint
    {
        public Unmade() => throw new ArgumentException("Unmade takes a setting it wasn't given.");

        public bool Match(HttpContext? httpContext, IRouter? route, string routeKey, RouteValueDictionary values, RouteDirection routeDirection) => true;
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
