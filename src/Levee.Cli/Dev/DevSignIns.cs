using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Levee.Cli;

/// <summary>
/// The one identity armed for the run's next sign-in: the latest arm replaces the one before, and the first Host's ask it
/// fits takes it, once. It's kept a short while only, since a browser left on a provider's page would otherwise sign in,
/// much later, as someone a command named long before.
/// </summary>
internal sealed class DevSignInArming(TimeProvider time)
{
    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);

    private readonly Lock _gate = new();
    private DevSignInArmed? _armed;

    public DevSignInArmed Arm(DevSignInArm arm)
    {
        lock (_gate)
        {
            return _armed = new(arm, time.GetUtcNow() + Lifetime);
        }
    }

    public DevSignInArmed? Armed()
    {
        lock (_gate)
        {
            return Live();
        }
    }

    public DevSignInArm? Take(DevSignInTake take)
    {
        lock (_gate)
        {
            if (Live() is not { } armed || !armed.Arm.Fits(take))
            {
                return null;
            }
            _armed = null;
            return armed.Arm;
        }
    }

    public bool Disarm()
    {
        lock (_gate)
        {
            var was = Live() is not null;
            _armed = null;
            return was;
        }
    }

    private DevSignInArmed? Live() => _armed is { } armed && armed.Expires > time.GetUtcNow() ? armed : _armed = null;
}

/// <summary>
/// The collector's sign-in routes: an arm from the CLI (or the UI's session, held to its origin and antiforgery as every
/// change), what's armed, and a Host's take, which only a bearer makes: the CLI's, or the credential of a Host that signs people in.
/// </summary>
internal static class DevSignInRoutes
{
    public static void Map(IEndpointRouteBuilder routes, DevCollector collector)
    {
        routes.MapPost(DevShapes.SignInArm, async (HttpContext http) =>
        {
            var arm = await ReadAsync<DevSignInArm>(http);
            if (arm is null)
            {
                return Refused("An arm is { \"v\": 1, \"as\": \"<email or subject>\", \"client\": \"<the web's Identity:ClientId>\" }, and a scheme or a tenant where it's held to one.");
            }
            arm = arm with { Challenge = arm.Challenge is { } code ? DevSignInArm.Code(code) : null };
            if (Unfit(arm) is { } why)
            {
                return Refused(why);
            }
            return Results.Json(collector.SignIns.Arm(arm with { As = arm.As.Trim() }), DevJson.Served);
        });
        routes.MapGet(DevShapes.SignInArm, () => collector.SignIns.Armed() is { } armed ? Results.Json(armed, DevJson.Served) : Results.NoContent());
        routes.MapDelete(DevShapes.SignInArm, () => collector.SignIns.Disarm() ? Results.NoContent() : Results.NotFound());
        routes.MapPost(DevShapes.SignInTake, async (HttpContext http) =>
        {
            // A Host's own credential takes an arm only for a Host that signs people in; any other leaves it for one that does.
            if (http.Items[typeof(DevRunnable)] is DevRunnable { SignsIn: false } host)
            {
                return Results.Json(new { message = $"{host.Name} signs no one in, so it takes no sign-in's arm." }, DevJson.Served, statusCode: StatusCodes.Status403Forbidden);
            }
            var take = await ReadAsync<DevSignInTake>(http);
            if (take is null || take.Scheme.Length is 0 or > DevSignInArm.Longest)
            {
                return Refused("A take is { \"v\": 1, \"scheme\": \"<scheme>\" }, and the tenant's partition and the web's client where known.");
            }
            return collector.SignIns.Take(take) is { } arm ? Results.Json(arm, DevJson.Served) : Results.NoContent();
        }).WithMetadata(DevCollector.BearerOnly.Instance, DevCollector.HostRoute.Instance);
    }

    private static string? Unfit(DevSignInArm arm) =>
        string.IsNullOrWhiteSpace(arm.As) ? "An arm names who signs in: \"as\", an email or a subject."
        // Held to no client or challenge, whichever sign-in came first would take it.
        : string.IsNullOrWhiteSpace(arm.Client) && string.IsNullOrWhiteSpace(arm.Challenge)
            ? "An arm names the web's client it's held to (\"client\", the web's Identity:ClientId), or the sign-in it approves (\"challenge\", the code its page shows)."
        : arm.Challenge is { } code && !DevSignInArm.IsCode(code) ? "An arm's \"challenge\" is the code the dev provider's page shows, eight letters and digits (ABCD-EFGH)."
        : new[] { arm.As, arm.Scheme, arm.Tenant, arm.Client }.Any(s => s?.Length > DevSignInArm.Longest) ? $"Each of an arm's names is {DevSignInArm.Longest} characters at most."
        : arm.As.Any(char.IsControl) ? "An arm's \"as\" is one line of text."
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
