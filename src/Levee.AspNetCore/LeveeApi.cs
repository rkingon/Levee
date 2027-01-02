using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.AspNetCore;

/// <summary>
/// An app's public API: routes it designs (paths, versions, resources), each answered by the operation its handler returns,
/// sent through the <see cref="Dispatcher"/> as the caller the host supplies.
/// </summary>
[Brief("A public API of the app's own design (routes, versions)",
    Shape = "In a Projection, MapLeveeApi(prefix, caller, document) groups minimal-API routes, each returning the operation it sends from its path, query and LeveeBody<T> (.Created(...) for a 201); the caller a delegate the Host or Composition supplies; AddLeveeOpenApi(document) documents it.",
    Index = "`MapLeveeApi` in a Projection, each route returning its operation; `AddLeveeOpenApi`",
    Doc = "docs/clients.md#A public API")]
public static class LeveeApiEndpointRouteBuilderExtensions
{
    /// <summary>
    /// A group of the app's public routes under <paramref name="prefix"/>, in OpenAPI document <paramref name="document"/>.
    /// A route whose handler returns an operation is sent through the dispatcher as <paramref name="caller"/> makes it, with
    /// the request's <c>Idempotency-Key</c>, and answered with what it returned: 200, or 201 with
    /// <see cref="Created{TResult}"/>; a failure, or a request that can't be read, as a problem. Any other route in the group
    /// is the app's own, documented as ASP.NET Core documents it.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0026", Justification = "The overloads differ by the caller's delegate, not by the optional document.")]
    public static RouteGroupBuilder MapLeveeApi(this IEndpointRouteBuilder endpoints, string prefix, Func<HttpContext, ValueTask<Principal?>> caller,
        string document = LeveeOpenApiServiceCollectionExtensions.DefaultDocument)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentException.ThrowIfNullOrWhiteSpace(document);
        var group = endpoints.MapGroup(prefix).WithGroupName(document).WithMetadata(new LeveeApiGroup(document));
        IEndpointConventionBuilder conventions = group;
        conventions.Add(LeveeApiRoutes.Bind);
        conventions.Finally(endpoint => LeveeApiRoutes.Hold(endpoint, caller));
        return group;
    }

    /// <summary>As the other overload, for a host whose authentication needs no I/O.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0026", Justification = "The overloads differ by the caller's delegate, not by the optional document.")]
    public static RouteGroupBuilder MapLeveeApi(this IEndpointRouteBuilder endpoints, string prefix, Func<HttpContext, Principal?> caller,
        string document = LeveeOpenApiServiceCollectionExtensions.DefaultDocument)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return endpoints.MapLeveeApi(prefix, http => ValueTask.FromResult(caller(http)), document);
    }

    /// <summary>
    /// Answers the route's operation 201 Created, its <c>Location</c> made by <paramref name="location"/> from the result and
    /// the request (<c>$"{request.PathBase}{request.Path}/{created.Id}"</c>). Only on a
    /// <see cref="MapLeveeApi(IEndpointRouteBuilder, string, Func{HttpContext, ValueTask{Principal?}}, string)"/> route that
    /// returns an operation answering <typeparamref name="TResult"/>.
    /// </summary>
    public static RouteHandlerBuilder Created<TResult>(this RouteHandlerBuilder route, Func<TResult, HttpRequest, string> location)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(location);
        // Read as the dispatcher reads an answer it kept: one from before a member was retired still replays.
        route.WithMetadata(new LeveeCreated(typeof(TResult), (answer, request) => location(answer.Deserialize<TResult>(LeveeJson.Answers)!, request)));
        ((IEndpointConventionBuilder)route).Finally(LeveeApiRoutes.HeldToARoute);
        return route;
    }

    /// <summary>
    /// Answers the operation's <paramref name="code"/> as <paramref name="to"/>, its kind, message, fields and trace kept: a
    /// code an operation stopped declaring, kept for the clients built on it. The document lists <paramref name="to"/> for
    /// this route, not <paramref name="code"/>.
    /// </summary>
    public static RouteHandlerBuilder Translates(this RouteHandlerBuilder route, string code, string to)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(to);
        route.WithMetadata(new LeveeTranslation(code, to));
        ((IEndpointConventionBuilder)route).Finally(LeveeApiRoutes.HeldToARoute);
        return route;
    }
}

/// <summary>
/// A public route's JSON body, read as the operation's input is read on <c>/ops</c> (Levee's wire options: an unknown member,
/// a member sent twice or a number in quotes refused), whatever the host's own JSON options are. One that can't be read is
/// answered <c>input.invalid</c> before the route's handler runs.
/// </summary>
public sealed class LeveeBody<T>
{
    private LeveeBody(T value) => Value = value;

    public T Value { get; }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1000", Justification = "ASP.NET Core binds a parameter by its type's own static BindAsync.")]
    public static async ValueTask<LeveeBody<T>?> BindAsync(HttpContext context, ParameterInfo parameter)
    {
        ArgumentNullException.ThrowIfNull(context);
        // The bytes a caller delegate verified, if it read them; buffered, so an empty body is no body however it was sent.
        var bytes = await LeveeRawBody.ReadAsync(context.Request, int.MaxValue, context.RequestAborted);
        if (bytes.Length == 0)
        {
            throw new LeveeBodyUnreadException(Error.Validation(LeveeErrors.InvalidInput, "This route reads a JSON body: send one."));
        }
        using var body = new MemoryStream(bytes, writable: false);
        T? value;
        try
        {
            value = await JsonSerializer.DeserializeAsync<T>(body, LeveeJson.Options, context.RequestAborted);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Refused as /ops refuses an input: a converter's or a constructor's refusal with its detail, anything else without.
            throw new LeveeBodyUnreadException(ContractWire.Refused(typeof(T).Name, e, refused => LeveeApiRoutes.BodyRefused(context, refused)));
        }
        if (value is null)
        {
            throw new LeveeBodyUnreadException(Error.Validation(LeveeErrors.InvalidInput, "This route's body is null: send its JSON object."));
        }
        // What the route's schema says of the body at every depth, whatever of it reaches the operation the route sends.
        using var read = JsonDocument.Parse(bytes);
        return ContractWire.HeldNull(read.RootElement, typeof(T), ContractWire.Root) is { } held
            ? throw new LeveeBodyUnreadException(Error.InvalidInput(held, typeof(T).Name))
            : new LeveeBody<T>(value);
    }
}

/// <summary>The group a route is in: the document that shows it.</summary>
internal sealed record LeveeApiGroup(string Document);

/// <summary>A route the dispatcher answers: the operation its handler returns, and the type of its body, if it reads one.</summary>
internal sealed record LeveeApiRoute(OperationDescriptor Descriptor, Type? Body);

internal sealed record LeveeCreated(Type Result, Func<JsonElement, HttpRequest, string> Location);

internal sealed record LeveeTranslation(string Code, string To);

/// <summary>A body that isn't the route's: answered as the problem it carries, never thrown past the route.</summary>
#pragma warning disable CA1064 // Thrown from a route's binding to its own wrapper, never seen outside Levee.
internal sealed class LeveeBodyUnreadException(Error error) : Exception(error.Message)
#pragma warning restore CA1064
{
    public Error Error { get; } = error;
}

internal static class LeveeApiRoutes
{
    private static readonly object Caller = new();

    // Set with the caller, from the selection it was mapped from, and read only by that caller's send.
    private static readonly object Proven = new();

    private static Error Unbound => Error.Validation(LeveeErrors.InvalidInput, "A route value, query value or header this route reads is missing or isn't its type.");

    /// <summary>
    /// A route whose handler returns an operation is the dispatcher's to answer: refused as the routes are built if the
    /// operation isn't one it can answer there (none in the catalog, a subscription, a write on a method a browser may send unasked).
    /// </summary>
    public static void Bind(EndpointBuilder endpoint)
    {
        if (endpoint.Metadata.OfType<MethodInfo>().FirstOrDefault() is not { } method || Returned(method.ReturnType) is not { } returned
            || !typeof(IOperation).IsAssignableFrom(returned))
        {
            return;
        }
        var route = Named(endpoint);
        var catalog = endpoint.ApplicationServices.GetRequiredService<OperationCatalog>();
        if (catalog.Find(returned) is not { } descriptor)
        {
            throw new InvalidOperationException(
                $"{route} returns {returned.Name}, which isn't an operation in the catalog. Fix: return the operation's own record, one the Host serves.");
        }
        if (descriptor.Streams)
        {
            throw new InvalidOperationException(
                $"{route} returns {returned.Name}, a subscription, which a route answers once. Fix: subscribe to it on /ops/{descriptor.Name}/events.");
        }
        var methods = endpoint.Metadata.OfType<HttpMethodMetadata>().LastOrDefault()?.HttpMethods ?? [];
        if (!descriptor.ReadOnly && (methods.Count == 0 || methods.Any(m => HttpMethods.IsGet(m) || HttpMethods.IsHead(m))))
        {
            throw new InvalidOperationException(
                $"{route} sends {descriptor.Name}, which writes, on a method a browser or a cache may send unasked. Fix: map it with MapPost, MapPut, MapPatch or MapDelete.");
        }
        var body = method.GetParameters().Select(p => p.ParameterType).FirstOrDefault(t => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(LeveeBody<>));
        var levee = new LeveeApiRoute(descriptor, body?.GetGenericArguments()[0]);
        endpoint.Metadata.Add(levee);
        endpoint.FilterFactories.Add((_, next) =>
        {
            // Every convention has run by now: the route's own (Created, Translates) included.
            var answer = Answer.Of(endpoint, levee, route);
            return invocation => DispatchAsync(invocation, next, levee, answer, route);
        });
    }

    /// <summary>
    /// The caller first, as on <c>/ops</c>, before the route binds anything (a delegate verifying a signature reads the body
    /// itself, held to its cap, and a body over it is answered 413 before anything is sent); then what the request's binding
    /// refuses (a route value or query that isn't its type, a body that isn't the route's) is answered <c>input.invalid</c>,
    /// whether or not the host throws on a bad request.
    /// </summary>
    public static void Hold(EndpointBuilder endpoint, Func<HttpContext, ValueTask<Principal?>> caller)
    {
        if (endpoint.Metadata.OfType<LeveeApiRoute>().FirstOrDefault() is null || endpoint.RequestDelegate is not { } inner)
        {
            return;
        }
        // Known once ASP.NET Core has read the handler's parameters, after the group's conventions ran.
        if (endpoint.Metadata.OfType<IAcceptsMetadata>().Any())
        {
            throw new InvalidOperationException(
                $"{Named(endpoint)} reads its body with ASP.NET Core's own binding, which takes what Levee's wire refuses. Fix: take the body as LeveeBody<{BodyName(endpoint.Metadata.OfType<MethodInfo>().First())}>.");
        }
        var answer = Answer.Of(endpoint, endpoint.Metadata.OfType<LeveeApiRoute>().First(), Named(endpoint));
        endpoint.RequestDelegate = async http =>
        {
            Error? refused = null;
            try
            {
                var (principal, failure, selection) = await LeveeEndpointRouteBuilderExtensions.IdentifySelectedAsync(http, caller);
                if (principal is null)
                {
                    refused = failure!;
                }
                else
                {
                    http.Items[Caller] = principal;
                    http.Items[Proven] = LeveeEndpointRouteBuilderExtensions.ProvenPerson(http, selection, principal);
                    await inner(http);
                }
            }
            catch (LeveeBodyUnreadException e) when (!http.Response.HasStarted)
            {
                refused = e.Error;
            }
            catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status400BadRequest && !http.Response.HasStarted)
            {
                refused = Error.Validation(LeveeErrors.InvalidInput, e.Message);
            }
            catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge && !http.Response.HasStarted)
            {
                await TooLarge(answer.Translate(Error.Validation(LeveeErrors.InvalidInput, e.Message)), http).ExecuteAsync(http);
                return;
            }
            if (refused is not null)
            {
                await LeveeProblems.Result(answer.Translate(refused), http, LeveeJson.Options).ExecuteAsync(http);
            }
        };
    }

    /// <summary>
    /// A body over its cap: unreadable as any body the route can't read, answered 413 rather than its kind's 400, so the
    /// sender knows to send less rather than to send it again.
    /// </summary>
    private static IResult TooLarge(Error error, HttpContext http)
    {
        var problem = LeveeProblems.Problem(error, http) with { Title = "Content Too Large", Status = StatusCodes.Status413PayloadTooLarge };
        return Results.Json(problem, LeveeJson.Options, "application/problem+json", problem.Status);
    }

    /// <summary>What only a route the dispatcher answers can carry, refused on any other as the routes are built.</summary>
    public static void HeldToARoute(EndpointBuilder endpoint)
    {
        if (endpoint.Metadata.OfType<LeveeApiRoute>().FirstOrDefault() is null)
        {
            throw new InvalidOperationException(
                $"{Named(endpoint)} is answered Created or Translates, which only a route the dispatcher answers can be. Fix: map it in MapLeveeApi's group, its handler returning the operation it sends.");
        }
    }

    private static async ValueTask<object?> DispatchAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next, LeveeApiRoute route, Answer answer,
        string named)
    {
        var http = invocation.HttpContext;
        var returned = await next(invocation);
        if (returned is not IOperation operation)
        {
            return returned switch
            {
                // A host that doesn't throw on a bad request still runs the filters, the handler answering nothing.
                EmptyHttpResult when http.Response.StatusCode == StatusCodes.Status400BadRequest => LeveeProblems.Result(answer.Translate(Unbound), http, LeveeJson.Options),
                // A filter of the app's own answered instead (a refusal, a rate limit): what it answered stands.
                not null => returned,
                null => throw new InvalidOperationException($"{named} returned no operation. Fix: return the {route.Descriptor.Name} it sends."),
            };
        }
        if (http.Items[Caller] is not Principal principal)
        {
            throw new InvalidOperationException($"{named} was reached without its caller: the group's request delegate was replaced.");
        }
        var dispatcher = http.RequestServices.GetRequiredService<Dispatcher>();
        var result = await dispatcher.SendBoundAsync(operation, principal, LeveeEndpointRouteBuilderExtensions.IdempotencyKey(http),
            LeveeEndpointRouteBuilderExtensions.Arrival(http) with { Person = http.Items[Proven] as string }, http.RequestAborted);
        if (!result.IsSuccess)
        {
            return LeveeProblems.Result(answer.Translate(result.Error), http, LeveeJson.Options);
        }
        if (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method))
        {
            LeveeEndpointRouteBuilderExtensions.CallersOwn(http);
        }
        if (answer.Created is { } created)
        {
            http.Response.Headers.Location = created.Location(result.Value, http.Request);
            return Results.Json(result.Value, LeveeJson.Options, statusCode: StatusCodes.Status201Created);
        }
        return Results.Json(result.Value, LeveeJson.Options);
    }

    private static readonly Action<Microsoft.Extensions.Logging.ILogger, string, Exception?> BodyRefusedMessage =
        Microsoft.Extensions.Logging.LoggerMessage.Define<string>(Microsoft.Extensions.Logging.LogLevel.Warning, new(3, "BodyRefused"),
            "{Route}'s body was refused by what reads it, with no detail the caller is shown");

    /// <summary>A body refused by something other than its own validation: logged, since the caller is told nothing of it.</summary>
    internal static void BodyRefused(HttpContext http, Exception e)
    {
        if (http.RequestServices.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()?.CreateLogger("Levee.AspNetCore") is { } log)
        {
            BodyRefusedMessage(log, http.GetEndpoint()?.DisplayName ?? http.Request.Path, e);
        }
    }

    private static string BodyName(MethodInfo method) =>
        method.GetParameters().FirstOrDefault(p => !p.ParameterType.IsPrimitive && p.ParameterType != typeof(string)
            && !typeof(HttpContext).IsAssignableFrom(p.ParameterType))?.ParameterType.Name ?? "<YourBody>";

    /// <summary>The type a handler's return carries: its own, or a task's.</summary>
    private static Type? Returned(Type type) =>
        type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(Task<>) || type.GetGenericTypeDefinition() == typeof(ValueTask<>))
            ? type.GetGenericArguments()[0]
            : type == typeof(void) || type == typeof(Task) || type == typeof(ValueTask) ? null : type;

    private static string Named(EndpointBuilder endpoint) =>
        endpoint is RouteEndpointBuilder { RoutePattern.RawText: { } pattern }
            ? $"{string.Join(", ", endpoint.Metadata.OfType<HttpMethodMetadata>().LastOrDefault()?.HttpMethods ?? [])} {pattern}".Trim()
            : endpoint.DisplayName ?? "A route";

    /// <summary>How a route answers beyond the dispatcher's result: a 201, and the codes it keeps for old clients.</summary>
    internal sealed record Answer(LeveeCreated? Created, IReadOnlyDictionary<string, string> Translations)
    {
        public Error Translate(Error error) => Translations.TryGetValue(error.Code, out var to) ? error.Renamed(to) : error;

        public static Answer Of(EndpointBuilder endpoint, LeveeApiRoute route, string named)
        {
            var created = endpoint.Metadata.OfType<LeveeCreated>().ToList();
            if (created.Count > 1)
            {
                throw new InvalidOperationException($"{named} is answered Created twice. Fix: call .Created(...) once.");
            }
            if (created is [{ } one] && !one.Result.IsAssignableFrom(route.Descriptor.ResultType))
            {
                throw new InvalidOperationException(
                    $"{named} is answered Created from a {one.Result.Name}, but {route.Descriptor.Name} answers {route.Descriptor.ResultType.Name}. Fix: .Created(({route.Descriptor.ResultType.Name} created, HttpRequest request) => <YourLocation>).");
            }
            var translations = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var translation in endpoint.Metadata.OfType<LeveeTranslation>())
            {
                if (!translations.TryAdd(translation.Code, translation.To))
                {
                    throw new InvalidOperationException($"{named} translates {translation.Code} twice. Fix: translate each code once.");
                }
            }
            return new Answer(created.FirstOrDefault(), translations);
        }
    }
}
