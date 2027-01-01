using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Levee.Cli;

/// <summary>
/// The stand-ins' state under dev, one for every Host of the run: each provider's chosen scenario and generation, each
/// person's state. Its generations carry the collector's own epoch, so one started again never repeats a generation a kept
/// answer was keyed by.
/// </summary>
internal sealed class DevStandInState
{
    private readonly Lock _gate = new();
    private readonly string _epoch = Guid.NewGuid().ToString("N")[..8];
    private readonly Dictionary<string, string> _scenarios = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _generations = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Provider, string Person), string> _states = [];

    public DevStandIn Of(string provider)
    {
        lock (_gate)
        {
            return new DevStandIn(_scenarios.GetValueOrDefault(provider), Generation(provider));
        }
    }

    public void Choose(string provider, string? scenario)
    {
        lock (_gate)
        {
            if (scenario is null)
            {
                _scenarios.Remove(provider);
            }
            else
            {
                _scenarios[provider] = scenario;
            }
        }
    }

    public DevStandInPerson Person(string provider, string person)
    {
        lock (_gate)
        {
            return new DevStandInPerson(_states.GetValueOrDefault((provider, person)), Generation(provider));
        }
    }

    public DevStandInKept Keep(string provider, string person, DevStandInKeep keep)
    {
        lock (_gate)
        {
            var current = Generation(provider);
            if (current != keep.Generation)
            {
                return new DevStandInKept(false, current);
            }
            _states[(provider, person)] = keep.State;
            return new DevStandInKept(true, current);
        }
    }

    public DevStandIn Reset(string provider, string? person)
    {
        lock (_gate)
        {
            foreach (var key in _states.Keys.Where(k => k.Provider == provider && (person is null || k.Person == person)).ToList())
            {
                _states.Remove(key);
            }
            _generations[provider] = _generations.GetValueOrDefault(provider) + 1;
            return new DevStandIn(_scenarios.GetValueOrDefault(provider), Generation(provider));
        }
    }

    private string Generation(string provider) => $"{_epoch}:{_generations.GetValueOrDefault(provider).ToString(System.Globalization.CultureInfo.InvariantCulture)}";
}

/// <summary>
/// The stand-ins' routes: what a Host's store reads and writes over its own credential, or the CLI over the run's token;
/// never a browser's session, whose controls go through a Host. Answered as the wire writes, every member, a null one as
/// null, for the Host's strict read.
/// </summary>
internal static class DevStandInRoutes
{
    public static void Map(IEndpointRouteBuilder routes, DevCollector collector)
    {
        var state = collector.StandIns;
        Held(routes.MapGet(DevShapes.StandIns + "/{provider}", (string provider) =>
            Named(provider) is { } why ? Refused(why) : Results.Json(state.Of(provider), DevJson.Wire)));
        Held(routes.MapPost(DevShapes.StandIns + "/{provider}/scenario", async (HttpContext http, string provider) =>
        {
            if (Named(provider) is { } why)
            {
                return Refused(why);
            }
            var choice = await ReadAsync<DevStandInChoice>(http);
            if (choice is null || choice.Scenario is { Length: 0 or > DevShapes.StandInName })
            {
                return Refused("A choice is { \"v\": 1, \"scenario\": \"<the scenario>\" }, or null for the provider's default stand-in.");
            }
            state.Choose(provider, choice.Scenario);
            return Results.Json(state.Of(provider), DevJson.Wire);
        }));
        Held(routes.MapGet(DevShapes.StandIns + "/{provider}/people/{person}", (string provider, string person) =>
            (Named(provider) ?? Named(person)) is { } why ? Refused(why) : Results.Json(state.Person(provider, person), DevJson.Wire)));
        Held(routes.MapPost(DevShapes.StandIns + "/{provider}/people/{person}", async (HttpContext http, string provider, string person) =>
        {
            if ((Named(provider) ?? Named(person)) is { } why)
            {
                return Refused(why);
            }
            var keep = await ReadAsync<DevStandInKeep>(http);
            if (keep is null || keep.State.Length > DevShapes.StandInBytes)
            {
                return Refused($"A keep is {{ \"v\": 1, \"state\": \"<at most {DevShapes.StandInBytes} characters>\", \"generation\": \"<the generation it was read under>\" }}.");
            }
            return Results.Json(state.Keep(provider, person, keep), DevJson.Wire);
        }));
        Held(routes.MapPost(DevShapes.StandIns + "/{provider}/reset", async (HttpContext http, string provider) =>
        {
            var reset = await ReadAsync<DevStandInReset>(http);
            if ((Named(provider) ?? (reset?.Person is { } person ? Named(person) : null)) is { } why)
            {
                return Refused(why);
            }
            if (reset is null)
            {
                return Refused("A reset is { \"v\": 1, \"person\": \"<the person>\" }, or null for every person.");
            }
            return Results.Json(state.Reset(provider, reset.Person), DevJson.Wire);
        }));
    }

    // A Host's own credential, or the CLI's token; never a browser's cookie.
    private static void Held(IEndpointConventionBuilder route) => route.WithMetadata(DevCollector.BearerOnly.Instance, DevCollector.HostRoute.Instance);

    private static string? Named(string name) =>
        string.IsNullOrWhiteSpace(name) || name.Length > DevShapes.StandInName || name.Any(char.IsControl)
            ? $"A provider's or a person's name is one line of at most {DevShapes.StandInName} characters."
            : null;

    private static async Task<T?> ReadAsync<T>(HttpContext http)
        where T : class
    {
        try
        {
            return await http.Request.ReadFromJsonAsync<T>(DevJson.Wire, http.RequestAborted);
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    private static IResult Refused(string message) => Results.Json(new { message }, DevJson.Served, statusCode: StatusCodes.Status400BadRequest);
}
