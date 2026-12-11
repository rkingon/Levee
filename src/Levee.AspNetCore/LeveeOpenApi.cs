using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;

namespace Levee.AspNetCore;

/// <summary>The OpenAPI document of an app's public API, as true to the wire as <c>GET /ops</c> is.</summary>
public static class LeveeOpenApiServiceCollectionExtensions
{
    /// <summary>The document a public API is in unless it names another: ASP.NET Core's own default.</summary>
    public const string DefaultDocument = "v1";

    /// <summary>
    /// ASP.NET Core's OpenAPI document <paramref name="document"/>, showing only the routes of
    /// <see cref="LeveeApiEndpointRouteBuilderExtensions.MapLeveeApi(Microsoft.AspNetCore.Routing.IEndpointRouteBuilder, string, Func{Microsoft.AspNetCore.Http.HttpContext, ValueTask{Principal?}}, string)"/>'s
    /// group of that name (never <c>/ops</c>). Each route the dispatcher answers is shown as its operation is: its body
    /// and answer by the wire's schemas, described by the contract's vocabulary; its failures as problems, the codes it can
    /// answer under <c>x-levee-codes</c>; an optional <c>Idempotency-Key</c> on a write; its operation, access and effects
    /// under <c>x-levee-operation</c>, <c>x-levee-access</c> and <c>x-levee-effects</c>. How a caller signs in is the
    /// app's: add its security scheme in <paramref name="configure"/>. Serve it with <c>MapOpenApi()</c>.
    /// </summary>
    public static IServiceCollection AddLeveeOpenApi(this IServiceCollection services, string document = DefaultDocument, Action<OpenApiOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(document);
        return services.AddOpenApi(document, options =>
        {
            options.ShouldInclude = description => description.ActionDescriptor.EndpointMetadata.OfType<LeveeApiGroup>().Any(g => g.Document == document);
            options.AddOperationTransformer(new LeveeOperationTransformer());
            options.AddDocumentTransformer(new UnreferencedSchemas());
            configure?.Invoke(options);
        });
    }
}

/// <summary>A route the dispatcher answers, documented from its operation's contract rather than its handler's signature.</summary>
internal sealed class LeveeOperationTransformer : IOpenApiOperationTransformer
{
    private static readonly JsonSerializerOptions Reading = new() { Converters = { new OpenApiSchemaJsonConverter() } };

    public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        var metadata = context.Description.ActionDescriptor.EndpointMetadata;
        if (metadata.OfType<LeveeApiRoute>().FirstOrDefault() is not { } route)
        {
            return Task.CompletedTask;
        }
        var d = route.Descriptor;
        var catalog = context.ApplicationServices.GetRequiredService<OperationCatalog>();
        var translations = metadata.OfType<LeveeTranslation>().ToDictionary(t => t.Code, t => t.To, StringComparer.Ordinal);
        var created = metadata.OfType<LeveeCreated>().Any();

        if (string.IsNullOrEmpty(operation.Summary))
        {
            operation.Summary = string.IsNullOrEmpty(d.Summary) ? null : d.Summary;
        }
        operation.Extensions ??= new Dictionary<string, IOpenApiExtension>();
        operation.Extensions["x-levee-operation"] = new JsonNodeExtension(JsonValue.Create(d.Name));
        operation.Extensions["x-levee-access"] = new JsonNodeExtension(JsonValue.Create(d.Access));
        if (catalog.AccessWords.TryGetValue(d.Access, out var line))
        {
            operation.Extensions["x-levee-access-description"] = new JsonNodeExtension(JsonValue.Create(line));
        }
        operation.Extensions["x-levee-effects"] = new JsonNodeExtension(JsonValue.Create(EffectsJson.Name(d.Effects)));
        // What a client may branch on: a string, since a code a handler fails with undeclared still reaches the caller.
        var codes = d.Errors.Concat(catalog.Refusals).Concat(LeveeErrors.All)
            .Select(c => translations.TryGetValue(c, out var to) ? to : c)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        operation.Extensions["x-levee-codes"] = new JsonNodeExtension(new JsonArray([.. codes.Select(c => (JsonNode)JsonValue.Create(c))]));

        // The body is read by LeveeBody<T>, which ASP.NET Core can't see into: its schema is the wire's, as the route reads it.
        if (route.Body is { } body)
        {
            operation.RequestBody = new OpenApiRequestBody
            {
                Required = true,
                Content = new Dictionary<string, OpenApiMediaType>
                {
                    ["application/json"] = new() { Schema = Schema(LeveeJson.Schema(body, LeveeJson.Options), context.Document, Id(body)) },
                },
            };
        }
        if (!d.ReadOnly)
        {
            operation.Parameters ??= [];
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = "Idempotency-Key",
                In = ParameterLocation.Header,
                Required = false,
                Description = Declared.KeptByKey(d.Effects, d.Streams, replayable: LeveeJson.FindSecret(d.ResultType, LeveeJson.Options) is null)
                    ? "Sent again with the same key by the same caller, the write answers what it first answered instead of writing twice. 1 to 255 characters; refused from a caller who isn't signed in."
                    : "Sent again with the same key by the same caller, the write isn't done twice: its answer carries a secret, shown once, so a repeat is answered idempotency.replayed. 1 to 255 characters; refused from a caller who isn't signed in.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String, MinLength = 1, MaxLength = 255 },
            });
        }

        var answered = new OpenApiResponse
        {
            Description = created ? "Created: what the operation answered." : "What the operation answered.",
            Content = new Dictionary<string, OpenApiMediaType>
            {
                ["application/json"] = new() { Schema = Schema(LeveeJson.AnswerSchema(d.ResultType, LeveeJson.Options, d.ResultNulls), context.Document, $"{d.Name}.answer") },
            },
        };
        if (created)
        {
            answered.Headers = new Dictionary<string, IOpenApiHeader>
            {
                ["Location"] = new OpenApiHeader { Description = "Where what was created is.", Schema = new OpenApiSchema { Type = JsonSchemaType.String } },
            };
        }
        operation.Responses = new OpenApiResponses
        {
            [created ? "201" : "200"] = answered,
            ["default"] = new OpenApiResponse
            {
                Description = "A failure: branch on its code (x-levee-codes lists those this route is known to answer), never its message.",
                Content = new Dictionary<string, OpenApiMediaType>
                {
                    ["application/problem+json"] = new() { Schema = Problem(context.Document) },
                },
                Headers = new Dictionary<string, IOpenApiHeader>
                {
                    ["Retry-After"] = new OpenApiHeader
                    {
                        Description = "Seconds to wait before trying again, when the failure says (unavailable).",
                        Schema = new OpenApiSchema { Type = JsonSchemaType.Integer },
                    },
                },
            },
        };
        return Task.CompletedTask;
    }

    /// <summary>Every route's failure, one component: its kind by the names <c>OneKind</c> writes, which the exporter can't see into.</summary>
    private static IOpenApiSchema Problem(OpenApiDocument? document)
    {
        var problem = LeveeJson.AnswerSchema(typeof(ProblemView), LeveeJson.Options, nullable: false);
        problem["properties"]!["kind"] = new JsonObject
        {
            ["type"] = "string",
            ["enum"] = new JsonArray([.. Enum.GetValues<ErrorKind>().Select(k => (JsonNode)JsonValue.Create(OneKind.Name(k)))]),
        };
        return Schema(problem, document, "levee.problem", component: true);
    }

    /// <summary>A component's id for a type: its full name, as a component's id may be written.</summary>
    private static string Id(Type type) =>
        string.Concat((type.FullName ?? type.Name).Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '.'));

    /// <summary>
    /// The wire's schema as OpenAPI's. One that refers to itself (a type that holds itself) is a component of the document,
    /// its pointers rebased onto it, so they resolve from the document rather than from a schema that stood alone.
    /// </summary>
    private static IOpenApiSchema Schema(JsonNode wire, OpenApiDocument? document, string id, bool component = false)
    {
        if (document is null || !(component || Refers(wire)))
        {
            return wire.Deserialize<OpenApiSchema>(Reading)!;
        }
        Rebase(wire, $"#/components/schemas/{id}");
        document.AddComponent<IOpenApiSchema>(id, wire.Deserialize<OpenApiSchema>(Reading)!);
        return new OpenApiSchemaReference(id, document);
    }

    private static bool Refers(JsonNode? node) => node switch
    {
        JsonObject o => o.ContainsKey("$ref") || o.Any(p => Refers(p.Value)),
        JsonArray a => a.Any(Refers),
        _ => false,
    };

    private static void Rebase(JsonNode? node, string root)
    {
        switch (node)
        {
            case JsonObject o:
                if (o["$ref"] is JsonValue pointer && pointer.GetValue<string>() is { } at && at.StartsWith('#'))
                {
                    o["$ref"] = root + at[1..];
                }
                foreach (var (_, value) in o.ToList())
                {
                    Rebase(value, root);
                }
                break;
            case JsonArray a:
                foreach (var item in a)
                {
                    Rebase(item, root);
                }
                break;
        }
    }
}

/// <summary>
/// What ASP.NET Core made of a route's handler signature (the operation record it returns) and Levee replaced: a component
/// nothing outside the components reaches any longer, directly or through another, is dropped, so the document shows no
/// shape a client never sends or reads.
/// </summary>
internal sealed class UnreferencedSchemas : IOpenApiDocumentTransformer
{
    private const string Prefix = "#/components/schemas/";

    public async Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        if (document.Components?.Schemas is not { Count: > 0 } schemas)
        {
            return;
        }
        var written = JsonNode.Parse(await document.SerializeAsJsonAsync(OpenApiSpecVersion.OpenApi3_1, cancellationToken))!;
        var components = written["components"]!["schemas"]!.AsObject();
        written["components"]!.AsObject().Remove("schemas");
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<JsonNode?>([written]);
        while (pending.TryDequeue(out var node))
        {
            foreach (var id in Referenced(node))
            {
                if (reached.Add(id) && components[id] is { } schema)
                {
                    pending.Enqueue(schema);
                }
            }
        }
        foreach (var id in schemas.Keys.Where(id => !reached.Contains(id)).ToList())
        {
            schemas.Remove(id);
        }
    }

    /// <summary>The components a node refers to, by a pointer to one or into one.</summary>
    private static IEnumerable<string> Referenced(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                if (o["$ref"] is JsonValue pointer && pointer.GetValue<string>() is { } at && at.StartsWith(Prefix, StringComparison.Ordinal))
                {
                    var id = at[Prefix.Length..];
                    yield return (id.IndexOf('/', StringComparison.Ordinal) is var end and >= 0 ? id[..end] : id)
                        .Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
                }
                foreach (var (_, value) in o)
                {
                    foreach (var id in Referenced(value))
                    {
                        yield return id;
                    }
                }
                break;
            case JsonArray a:
                foreach (var item in a)
                {
                    foreach (var id in Referenced(item))
                    {
                        yield return id;
                    }
                }
                break;
        }
    }
}
