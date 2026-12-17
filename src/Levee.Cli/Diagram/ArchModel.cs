using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Levee.Cli;

/// <summary>
/// A fact something has to prove: known, with what proves it, or unknown, with why nothing does. Never guessed. A later
/// source (a running Host's report, <c>source: "runtime"</c>) may prove what the build couldn't: <see cref="Or"/>.
/// </summary>
[JsonConverter(typeof(EvidenceJson))]
internal sealed record Evidence<T>(bool Known, string Source, T? Value)
{
    /// <summary>What proves it, or why nothing does: a fact with neither isn't one, however it's made (a <c>with</c> too).</summary>
    public string Source { get; init => field = Proved(value); } = Proved(Source);

    private static string Proved(string source) =>
        !string.IsNullOrWhiteSpace(source) ? source : throw new ArgumentException("a fact says what proves it, or why nothing does.", nameof(source));

    /// <summary>This, or <paramref name="later"/> where this is unknown and it's known: a known fact is never replaced.</summary>
    public Evidence<T> Or(Evidence<T> later) => Known || !later.Known ? this : later;
}

internal static class Evidence
{
    public const string Runtime = "runtime";

    public static Evidence<T> Of<T>(T value, string source) => new(true, source, value);

    public static Evidence<T> Unknown<T>(string why) => new(false, why, default);
}

/// <summary>
/// What a Host's build says the app is (C3, v1): its projects by role and what they reference, its modules, the operations
/// and subscriptions it serves, its ports and their adapters, its tables and their isolation as its migrations install it (and
/// each context's count of them, unknown where its list isn't proved),
/// the clients that reference its contracts, and its sign-in methods. Every list in a fixed order, so the same build reads
/// the same bytes.
/// </summary>
internal sealed record ArchModel(
    int V,
    HostView Host,
    IReadOnlyList<RoleView> Roles,
    IReadOnlyList<ModuleView> Modules,
    IReadOnlyList<OperationNode> Operations,
    IReadOnlyList<SubscriptionNode> Subscriptions,
    IReadOnlyList<PortNode> Ports,
    IReadOnlyList<TableNode> Tables,
    IReadOnlyList<TableInventory> Inventories,
    IReadOnlyList<ClientNode> Clients,
    Evidence<IReadOnlyList<string>> SignInMethods)
{
    public const int Version = 1;
}

/// <param name="Solution">The solution the projects outside the Host's references were found in; null when it was read from a build alone, so none were looked for.</param>
internal sealed record HostView(string Assembly, string? Solution);

/// <param name="Reached"><c>host</c>, referenced by the Host's build; <c>solution</c>, a project its solution lists that it doesn't reference.</param>
/// <param name="References">The roled assemblies it references, by name.</param>
internal sealed record RoleView(string Assembly, string Role, string Reached, IReadOnlyList<string> References, IReadOnlyList<VendorView> Vendors);

/// <summary>A vendor an assembly declares (<c>[Provider]</c>), its actions, and what it uses in development.</summary>
internal sealed record VendorView(string Provider, IReadOnlyList<ActionView> Actions, Evidence<DevChoice> DevChoice);

/// <param name="Acts">What a repeat of it does at the vendor, as <c>[ProviderAction]</c> declares it (reads, idempotently, bykey, once).</param>
internal sealed record ActionView(string Name, string Acts);

/// <summary>What a vendor's calls reach in development, as <c>Levee.Http.DevUses</c> names it; written lower-case.</summary>
[JsonConverter(typeof(DevUseJson))]
internal enum DevUse
{
    StandIn,
    Sandbox,
    Local,
    Real,
    Off,
    Drop,

    /// <summary>Not a <c>DevUses</c>: every action a delivery, captured into the dev inbox rather than answered by a stand-in.</summary>
    Captured,
}

/// <summary>A dev choice as v1 writes it (<c>standin</c>, <c>sandbox</c>…), and nothing else read as one.</summary>
internal sealed class DevUseJson : JsonConverter<DevUse>
{
    public static string Name(DevUse use) => use.ToString().ToLowerInvariant();

    public override DevUse Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var written = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
        foreach (var use in Enum.GetValues<DevUse>())
        {
            if (Name(use) == written)
            {
                return use;
            }
        }
        throw new JsonException($"'{written}' isn't a dev choice: {string.Join(", ", Enum.GetValues<DevUse>().Select(Name))}.");
    }

    public override void Write(Utf8JsonWriter writer, DevUse value, JsonSerializerOptions options) => writer.WriteStringValue(Name(value));
}

internal sealed record DevChoice
{
    /// <param name="because">Why development reaches the real vendor: <see cref="DevUse.Real"/>'s alone, since another's would read as one.</param>
    public DevChoice(DevUse uses, string? because)
    {
        if (because is not null && uses != DevUse.Real)
        {
            throw new ArgumentException($"only real says why it's chosen, not {DevUseJson.Name(uses)}.", nameof(because));
        }
        Uses = uses;
        Because = because;
    }

    public DevUse Uses { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Because { get; }
}

/// <param name="MappedBy">The Adapter assemblies whose context maps the module's model (<c>LeveeMapsModule</c>).</param>
/// <param name="Source">What makes these assemblies the module's.</param>
internal sealed record ModuleView(string Name, IReadOnlyList<string> Assemblies, IReadOnlyList<string> MappedBy, string Source);

/// <param name="Assembly">The assembly declaring it.</param>
/// <param name="Effects">As the catalog writes them: <c>read</c>, <c>write</c>, <c>write|external</c>.</param>
/// <param name="Event">What its product events are called, where it isn't its name; <c>none</c> where it has none.</param>
/// <param name="Policy">Which callers the access policy lets through: the app's code decides, at run time.</param>
/// <param name="Enqueues">The jobs it enqueues.</param>
/// <param name="Writes">The tables it writes.</param>
internal sealed record OperationNode(
    string Name,
    string Assembly,
    string Access,
    string Effects,
    string Idempotency,
    string Scope,
    bool Internal,
    bool Handled,
    bool Versioned,
    string Summary,
    IReadOnlyList<string> Errors,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Event,
    Evidence<IReadOnlyList<string>> Policy,
    Evidence<IReadOnlyList<string>> Enqueues,
    Evidence<IReadOnlyList<string>> Writes);

/// <param name="Item">What each item it streams is.</param>
internal sealed record SubscriptionNode(string Name, string Assembly, string Access, string Scope, string Item, Evidence<IReadOnlyList<string>> Policy);

/// <param name="Port">The interface's full name: a <c>[Port]</c>, or an <c>IRepository&lt;T&gt;</c>'s.</param>
/// <param name="SelectedBy">The setting naming its adapter, where several serve it.</param>
/// <param name="Chosen">The adapter that serves it: the one there is, or what the setting names at run time.</param>
internal sealed record PortNode(
    string Port,
    string Assembly,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SelectedBy,
    IReadOnlyList<AdapterNode> Adapters,
    Evidence<string> Chosen);

internal sealed record AdapterNode(string Assembly, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name, string Lifetime);

/// <summary>
/// A DbContext's tables as a whole: how many its migrations make, where every one of them was read; unknown where one keeps its
/// builder where the reader doesn't follow, so no list of them is proved and none of them is in <see cref="ArchModel.Tables"/>.
/// </summary>
/// <param name="Context">The DbContext whose migrations they are.</param>
/// <param name="Assembly">Where those migrations are compiled.</param>
internal sealed record TableInventory(string Context, string Assembly, Evidence<int> Tables);

/// <param name="Name">As its migrations name it: qualified only where they qualify it.</param>
/// <param name="Context">The DbContext whose migrations make it.</param>
/// <param name="Assembly">Where those migrations are compiled: a Tool's stay the Tool's.</param>
/// <param name="Migration">The last migration that changed what's known of it.</param>
/// <param name="Declared">The isolation a migration installed where something before it may have left a policy too, so it isn't proved alone.</param>
/// <param name="Child">The root its rows are held to (<c>HoldChildToRoot</c>); a known null where none is.</param>
/// <param name="Parents">Each partition's parent, where it's the table naming them (<c>EnableScopeParents</c>); a known null where it isn't.</param>
internal sealed record TableNode(
    string Name,
    string Context,
    string Assembly,
    string Migration,
    Evidence<IsolationView> Isolation,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IsolationView? Declared,
    Evidence<ChildView?> Child,
    Evidence<ParentsView?> Parents,
    Evidence<bool> Feed,
    Evidence<bool> AppendOnly,
    Evidence<IReadOnlyList<string>> Writers);

/// <param name="Kind"><c>scope</c>, <c>partition</c>, <c>partition-read-only</c>, <c>parent</c>, <c>parent-writes</c>, <c>shared</c> or <c>platform</c>.</param>
internal sealed record IsolationView(
    string Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Column);

internal sealed record ChildView(string Root, string Key, string RootKey, string Column);

internal sealed record ParentsView(string PartitionColumn, string ParentColumn);

/// <param name="Process">Whether it runs (an executable), not a library webs share.</param>
/// <param name="Contracts">The Contracts assemblies whose operations the Host serves that its project references reach.</param>
/// <param name="PackageContracts">Those it reaches through a package.</param>
/// <param name="Calls">The operations it sends.</param>
internal sealed record ClientNode(
    string Assembly,
    string Role,
    bool Process,
    IReadOnlyList<string> Contracts,
    Evidence<IReadOnlyList<string>> PackageContracts,
    Evidence<IReadOnlyList<string>> Calls);

internal static class ArchModelJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        NewLine = "\n",
        // Names and summaries as written, not escaped: the bytes are compared, read by people and diffed in a PR.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Serialize(ArchModel model) => JsonSerializer.Serialize(model, Options) + "\n";

    /// <summary>
    /// A model read back: refused where it isn't JSON, its version isn't one this tool reads, or it isn't what v1 writes
    /// whole (a member missing or one it doesn't know), since either would compare as a fact that changed.
    /// </summary>
    public static ArchModel Parse(string text, string source)
    {
        try
        {
            // A member written twice would be read as either: it's refused, not guessed.
            using (var document = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false }))
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("v", out var v)
                    || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var version) || version != ArchModel.Version)
                {
                    throw new CliException($"{source} isn't an architecture model this version of Levee ({Cli.Version}) reads (v {ArchModel.Version}). "
                        + "Fix: write it again with this version: dotnet levee diagram --json.");
                }
            }
            var model = JsonSerializer.Deserialize<ArchModel>(text, Options) ?? throw new JsonException("it's null.");
            var read = JsonNode.Parse(text);
            if (Nulls(read).FirstOrDefault() is { } at)
            {
                throw new JsonException($"{at} is null, which v 1 never writes there.");
            }
            if (!JsonNode.DeepEquals(read, JsonNode.Parse(Serialize(model))))
            {
                throw new JsonException("it isn't what v 1 writes, whole: a member is missing, or one is there v 1 doesn't have.");
            }
            return model;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new CliException($"{source} isn't an architecture model: {e.Message} Fix: write it again: dotnet levee diagram --json.");
        }
    }

    // v 1 writes null in two places alone: a table's child or parents known to be none, and a Host read without its solution.
    private static IEnumerable<string> Nulls(JsonNode? node, string path = "$")
    {
        switch (node)
        {
            case null:
                yield return path;
                break;
            case JsonObject members:
                foreach (var (name, value) in members)
                {
                    if (value is null && ((name == "value" && (path.EndsWith(".child", StringComparison.Ordinal) || path.EndsWith(".parents", StringComparison.Ordinal)))
                        || (name == "solution" && path == "$.host")))
                    {
                        continue;
                    }
                    foreach (var at in Nulls(value, $"{path}.{name}"))
                    {
                        yield return at;
                    }
                }
                break;
            case JsonArray items:
                for (var i = 0; i < items.Count; i++)
                {
                    foreach (var at in Nulls(items[i], FormattableString.Invariant($"{path}[{i}]")))
                    {
                        yield return at;
                    }
                }
                break;
        }
    }
}

/// <summary>Known: <c>{ known, source, value }</c>, the value written even where it's null; unknown: <c>{ known, source }</c>.</summary>
internal sealed class EvidenceJson : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert.IsGenericType && typeToConvert.GetGenericTypeDefinition() == typeof(Evidence<>);

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(Of<>).MakeGenericType(typeToConvert.GetGenericArguments()[0]))!;

    private sealed class Of<T> : JsonConverter<Evidence<T>>
    {
        public override Evidence<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("known", out var k) || k.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw new JsonException("a fact has no known: true or false.");
            }
            var source = root.TryGetProperty("source", out var s) ? s.GetString() ?? "" : "";
            if (k.ValueKind == JsonValueKind.False)
            {
                return new(false, source, default);
            }
            return root.TryGetProperty("value", out var value)
                ? new(true, source, value.Deserialize<T>(options))
                : throw new JsonException("a known fact has no value.");
        }

        public override void Write(Utf8JsonWriter writer, Evidence<T> value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteBoolean("known", value.Known);
            writer.WriteString("source", value.Source);
            if (value.Known)
            {
                writer.WritePropertyName("value");
                JsonSerializer.Serialize(writer, value.Value, options);
            }
            writer.WriteEndObject();
        }
    }
}
