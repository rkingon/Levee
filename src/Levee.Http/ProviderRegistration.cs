using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Levee.Http;

/// <summary>A typed client as registered: its provider's name, the named HttpClient it sends through, its options and its wire.</summary>
internal sealed record ProviderRegistration(Type Client, string Name, string ClientName, ProviderOptions Options, JsonSerializerOptions Wire)
{
    public static ProviderRegistration Of<TClient>(ProviderOptions options)
        where TClient : class
    {
        var declared = typeof(TClient).GetCustomAttribute<ProviderAttribute>()
            ?? throw new InvalidOperationException(
                $"{typeof(TClient).Name} is registered as a typed provider client, but doesn't name its provider: mark it [Provider(\"name\")], the name its calls are logged and traced under.");
        if (string.IsNullOrWhiteSpace(declared.Name))
        {
            throw new InvalidOperationException($"{typeof(TClient).Name}'s [Provider] names no provider.");
        }
        ProviderActions<TClient>.Check();
        return new(typeof(TClient), declared.Name, $"Levee.Http:{typeof(TClient).FullName}", options.Checked(declared.Name), WireOf(declared.Naming));
    }

    /// <summary>
    /// The vendor's wire, as strict as the contract's (<see cref="LeveeJson.Options"/>) where strictness is what makes the record
    /// its schema: a required member missing, a null where the record says there's none, a member sent twice, a number as a
    /// string, an enum by number, each refused. A member the record doesn't name is skipped: a vendor adds fields without
    /// notice, and what the action needs is still held to the record, so a field renamed is a required one missing.
    /// </summary>
    private static JsonSerializerOptions WireOf(JsonKnownNamingPolicy naming)
    {
        var policy = naming switch
        {
            JsonKnownNamingPolicy.SnakeCaseLower => JsonNamingPolicy.SnakeCaseLower,
            JsonKnownNamingPolicy.SnakeCaseUpper => JsonNamingPolicy.SnakeCaseUpper,
            JsonKnownNamingPolicy.KebabCaseLower => JsonNamingPolicy.KebabCaseLower,
            JsonKnownNamingPolicy.KebabCaseUpper => JsonNamingPolicy.KebabCaseUpper,
            _ => JsonNamingPolicy.CamelCase,
        };
        var wire = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNamingPolicy = policy,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            AllowDuplicateProperties = false,
            NumberHandling = JsonNumberHandling.Strict,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        };
        wire.Converters.Add(new JsonStringEnumConverter(policy, allowIntegerValues: false));
        wire.MakeReadOnly();
        return wire;
    }
}

/// <summary>One of a typed client's actions, as its method declares it: <paramref name="KeyHeader"/> is the header a keyed one sends its key in.</summary>
internal sealed record ProviderAction(string Name, Acts Acts, string? KeyHeader, bool Billed)
{
    /// <summary>The IETF's header for a request's idempotency key (draft-ietf-httpapi-idempotency-key-header), which most vendors take.</summary>
    public const string StandardKeyHeader = "Idempotency-Key";
}

/// <summary>A typed client's actions, by the name of the method that sends as each: what a send is told by its caller's name.</summary>
internal static class ProviderActions<TClient>
{
    private static readonly Lazy<Dictionary<string, ProviderAction>> ByMethod = new(Declared);

    /// <summary>Every action declared once, checked as the client is registered rather than at its first send.</summary>
    public static void Check() => _ = ByMethod.Value;

    public static ProviderAction Find(string method) =>
        ByMethod.Value.TryGetValue(method, out var action)
            ? action
            : throw new InvalidOperationException(
                $"{(method.Length == 0 ? "A method" : method)} sends through ProviderClient<{typeof(TClient).Name}> but isn't one of {typeof(TClient).Name}'s actions: "
                + "mark it [ProviderAction(\"name\", Acts.Reads)], Acts.Idempotently or Acts.ByKey, so what it does at the vendor is declared, once, where it's sent.");

    private static Dictionary<string, ProviderAction> Declared()
    {
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var declared = typeof(TClient).GetMethods(all)
            .Select(m => (Method: m.Name, Action: m.GetCustomAttribute<ProviderActionAttribute>()))
            .Where(d => d.Action is not null)
            .ToList();
        if (declared.FirstOrDefault(d => string.IsNullOrWhiteSpace(d.Action!.Name)) is { Method: { } unnamed })
        {
            throw new InvalidOperationException($"{typeof(TClient).Name}.{unnamed}'s [ProviderAction] names no action.");
        }
        // A send finds its action by the name of the method it's in, and logs it by the action's: each names one.
        if (declared.GroupBy(d => d.Method).FirstOrDefault(g => g.Count() > 1) is { } overloaded)
        {
            throw new InvalidOperationException($"{typeof(TClient).Name} has {overloaded.Count()} actions named {overloaded.Key}: give each action a method of its own.");
        }
        if (declared.GroupBy(d => d.Action!.Name).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            throw new InvalidOperationException($"{typeof(TClient).Name} declares the action '{twice.Key}' on {string.Join(" and ", twice.Select(d => d.Method))}: give each a name of its own.");
        }
        return declared.ToDictionary(d => d.Method, d => Of(d.Method, d.Action!), StringComparer.Ordinal);
    }

    private static ProviderAction Of(string method, ProviderActionAttribute declared)
    {
        if (!Enum.IsDefined(declared.Acts))
        {
            throw new InvalidOperationException($"{typeof(TClient).Name}.{method}'s [ProviderAction] acts as {(int)declared.Acts}, which Acts doesn't name.");
        }
        if (declared.Acts != Acts.ByKey && declared.KeyHeader is not null)
        {
            throw new InvalidOperationException(
                $"{typeof(TClient).Name}.{method} acts {declared.Acts} and names a key header, {declared.KeyHeader}: a key is what an Acts.ByKey action is held by. "
                + "Fix: declare it Acts.ByKey and send its key, or take KeyHeader off.");
        }
        if (declared.Acts == Acts.ByKey && declared.Billed)
        {
            throw new InvalidOperationException(
                $"{typeof(TClient).Name}.{method} acts ByKey and is Billed: the vendor holds every send of a keyed action to one act, so every retry with its key is the one charge. "
                + "Fix: take Billed off; or, if the vendor charges each send whatever its key, declare it by what it does (Acts.Reads, Acts.Idempotently) with Billed = true and send no key.");
        }
        if (declared.KeyHeader is { } header && string.IsNullOrWhiteSpace(header))
        {
            throw new InvalidOperationException($"{typeof(TClient).Name}.{method}'s [ProviderAction] names an empty key header.");
        }
        return new(declared.Name, declared.Acts, declared.Acts == Acts.ByKey ? declared.KeyHeader ?? ProviderAction.StandardKeyHeader : null, declared.Billed);
    }
}
