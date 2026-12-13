using System.Reflection.Metadata;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

[assembly: MetadataUpdateHandler(typeof(Levee.Web.FragmentSource))]

namespace Levee.Web;

/// <summary>
/// The fragments' endpoints: mapped as the web starts, and mapped again the same way on each hot reload, so a fragment
/// added or changed under <c>dotnet watch</c> answers without a restart. A mapping the start would refuse is logged and
/// leaves the last one that mapped in service, each fragment at its route and with its bindings as they were then.
/// </summary>
internal sealed partial class FragmentSource : EndpointDataSource, IDisposable
{
    private readonly IServiceProvider _services;
    private readonly Func<IEnumerable<Type>> _fragments;
    // A remap and the source's disposal, one at a time, so none maps with a stopped web's services.
    private readonly Lock _remapping = new();
    private readonly Lock _gate = new();
    private IReadOnlyList<Endpoint> _endpoints;
    private CancellationTokenSource _changed = new();
    private IChangeToken _token;
    private bool _disposed;

    public FragmentSource(IServiceProvider services, Func<IEnumerable<Type>> fragments)
    {
        _services = services;
        _fragments = fragments;
        _endpoints = Map();
        _token = new CancellationChangeToken(_changed.Token);
        // Only dotnet watch's hot reload updates an assembly as it runs.
        if (MetadataUpdater.IsSupported)
        {
            Reloaded += Remap;
            services.GetService<IHostApplicationLifetime>()?.ApplicationStopped.Register(Dispose);
        }
    }

    public override IReadOnlyList<Endpoint> Endpoints
    {
        get
        {
            lock (_gate)
            {
                return _endpoints;
            }
        }
    }

    // The token made with its source, so routing asking for it as the source is disposed is still answered.
    public override IChangeToken GetChangeToken()
    {
        lock (_gate)
        {
            return _token;
        }
    }

    public void Dispose()
    {
        Reloaded -= Remap;
        lock (_remapping)
        {
            _disposed = true;
        }
    }

    internal void Remap()
    {
        CancellationTokenSource retired;
        lock (_remapping)
        {
            if (_disposed)
            {
                return;
            }
            IReadOnlyList<Endpoint> endpoints;
            try
            {
                endpoints = Map();
            }
            catch (InvalidOperationException refused)
            {
                LogRefused(_services.GetRequiredService<ILoggerFactory>().CreateLogger<FragmentSource>(), refused.Message);
                return;
            }
            lock (_gate)
            {
                _endpoints = endpoints;
                retired = _changed;
                _changed = new();
                _token = new CancellationChangeToken(_changed.Token);
            }
        }
        // Outside the locks: routing reads the endpoints and the next token as it's told.
        try
        {
            retired.Cancel();
        }
        finally
        {
            retired.Dispose();
        }
    }

    // Through MapMethods, as every fragment is mapped, so a remapped endpoint is the one the start made.
    private IReadOnlyList<Endpoint> Map()
    {
        var into = new Into(_services);
        FragmentEndpoints.MapEach(into, _fragments());
        return [.. into.DataSources.SelectMany(d => d.Endpoints)];
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The fragments changed as the web ran aren't mapped, since its start would refuse them; the last mapping that held stays in service, each fragment at its route and bindings as they were then, until a change fixes this: {Refusal}")]
    private static partial void LogRefused(ILogger logger, string refusal);

    private static event Action? Reloaded;

    /// <summary>Called by the runtime after a hot reload (<see cref="MetadataUpdateHandlerAttribute"/>).</summary>
    internal static void UpdateApplication(Type[]? updated) => Reloaded?.Invoke();

    private sealed class Into(IServiceProvider services) : IEndpointRouteBuilder
    {
        public IServiceProvider ServiceProvider => services;

        public ICollection<EndpointDataSource> DataSources { get; } = [];

        public IApplicationBuilder CreateApplicationBuilder() => new ApplicationBuilder(services);
    }
}
