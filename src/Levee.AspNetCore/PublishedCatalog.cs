using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Levee.AspNetCore;

/// <summary>
/// The operations a caller is listed as <c>catalog.json</c> has them, the shape <c>dotnet levee connect</c> writes another
/// platform's client from: the contract the generator wrote into each operation's build, and what its descriptor declares.
/// The tool reads the same of a build's metadata; <c>PublishedCatalogTests</c> holds the two to one catalog.
/// </summary>
internal static class PublishedCatalog
{
    private static readonly ConcurrentDictionary<Assembly, IReadOnlyDictionary<Type, string>> Contracts = new();

    public static JsonArray Of(IEnumerable<OperationDescriptor> operations, IReadOnlyList<string> refusals) =>
        new([.. operations.OrderBy(o => o.Name, StringComparer.Ordinal).Select(o => Operation(o, refusals))]);

    private static JsonObject Operation(OperationDescriptor o, IReadOnlyList<string> refusals)
    {
        var contract = JsonNode.Parse(Contract(o.InputType))!.AsObject();
        var written = new JsonObject
        {
            ["name"] = o.Name,
            ["access"] = o.Access,
            ["effects"] = Effects(o.Effects),
            ["idempotency"] = Name(o.Idempotency),
            ["platform"] = o.Platform,
            ["scope"] = o.Platform ? "platform" : o.Unscoped ? "unscoped" : o.CallerScoped ? "caller" : o.Level == ScopeLevel.Parent ? "parent" : "input",
            ["internal"] = o.Internal,
            ["streams"] = o.Streams,
            // The host answering is the one that serves it.
            ["handled"] = true,
            ["summary"] = o.Summary,
            ["type"] = contract["input"]!.DeepClone(),
            ["result"] = contract["result"]!.DeepClone(),
            ["replayable"] = contract["replayable"]!.DeepClone(),
            ["errors"] = Strings(o.Errors.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)),
            ["refusals"] = Strings(refusals),
        };
        // Each only where it says something, as the file has it.
        if (EventOf(o) is { Named: true } renamed)
        {
            written["event"] = renamed.Name;
        }
        if (typeof(IVersionedOperation).IsAssignableFrom(o.InputType))
        {
            written["versioned"] = true;
        }
        if (o.Joins != Join.None)
        {
            written["joins"] = Name(o.Joins);
        }
        if (o.Holders != Holders.Own)
        {
            written["holders"] = Name(o.Holders);
        }
        if (o.Module is { } module)
        {
            written["module"] = module;
        }
        if (o.Destructive)
        {
            written["destructive"] = true;
        }
        if (o.EndsPartition)
        {
            written["endsPartition"] = true;
        }
        written["types"] = contract["types"]!.DeepClone();
        return written;
    }

    private static string Contract(Type operation) =>
        Contracts.GetOrAdd(operation.Assembly, static assembly => assembly.GetCustomAttributes<LeveeContractAttribute>().ToDictionary(c => c.Operation, c => c.Contract))
            .TryGetValue(operation, out var contract)
            ? contract
            : throw new InvalidOperationException($"{operation.FullName}'s contract isn't in its build, where Levee's generator writes it, so the catalog can't say its shape. "
                + $"Fix: build {operation.Assembly.GetName().Name} with Levee's analyzers, as its package reference brings them.");

    private static (bool Named, string? Name) EventOf(OperationDescriptor o) =>
        o.InputType.GetCustomAttribute<ProductEventAttribute>(inherit: false) switch
        {
            null => (false, null),
            { Ignore: true } => (true, null),
            { Name: { } name } when name != o.Name => (true, name),
            _ => (false, null),
        };

    private static string Effects(Effects effects) =>
        string.Join('|', new[] { Levee.Effects.Read, Levee.Effects.Write, Levee.Effects.External }.Where(e => effects.HasFlag(e)).Select(Name));

    private static string Name<TEnum>(TEnum value)
        where TEnum : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    private static JsonArray Strings(IEnumerable<string> values) => new([.. values.Select(v => (JsonNode)v)]);
}
