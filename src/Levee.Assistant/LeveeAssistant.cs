using System.Collections.Frozen;
using System.Text.Json;
using Levee.Client;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Levee.Assistant;

/// <summary>How a person's operations are made into tools. Every choice has a default that works unset.</summary>
public sealed class LeveeAssistantOptions
{
    /// <summary>Narrows the tools, by an operation's metadata, say (<c>d.Get&lt;T&gt;()</c>). Unset, every operation the person is listed.</summary>
    public Func<OperationDescriptor, bool>? Include { get; set; }

    /// <summary>A tool's name. Unset, its operation's with each dot an underscore (<c>notes.create</c> is <c>notes_create</c>), as MCP names it.</summary>
    public Func<OperationDescriptor, string>? Name { get; set; }

    /// <summary>What the model reads of a tool. Unset, its operation's summary, else its name.</summary>
    public Func<OperationDescriptor, string>? Description { get; set; }

    /// <summary>
    /// Inputs the app fills rather than the model (a conversation's id), by their name on the wire: taken out of every tool's
    /// schema, whatever the model sends for them dropped, in any casing, and filled from the place's
    /// <see cref="AssistantPlace.With"/>. A tool taking one its place doesn't supply is refused as the tools are made.
    /// </summary>
    public IReadOnlyCollection<string> BoundInputs { get; set; } = [];

    /// <summary>
    /// Which tools ask before they run: each it picks is an <see cref="ApprovalRequiredAIFunction"/>, and asking is the app's
    /// (its chat client hands it the call to approve). Unset, none: every call just runs, judged as the person.
    /// </summary>
    public Func<OperationDescriptor, bool>? RequiresApproval { get; set; }

    /// <summary>
    /// A result as something other than its JSON (an <see cref="AIContent"/> the model should see), or null for the JSON. One
    /// that throws is logged, and the model told the call completed without seeing its result, never the JSON it would have hidden.
    /// </summary>
    public Func<OperationDescriptor, JsonElement, object?>? Render { get; set; }
}

/// <summary>
/// Where an assistant's tools act: a project (a partition's scope key), an organization (a parent), or none. The app binds it;
/// the model never chooses it. Its tools are the operations that run there alone, the place filled into each, and a call whose
/// input names another place is refused before it's sent. What a handler does then is the app's own code, as the person.
/// </summary>
public sealed class AssistantPlace
{
    private static readonly IReadOnlyDictionary<string, JsonElement> Empty = FrozenDictionary<string, JsonElement>.Empty;

    private AssistantPlace(string? scope, string? parent, IReadOnlyDictionary<string, JsonElement> inputs) => (Scope, Parent, Inputs) = (scope, parent, inputs);

    /// <summary>The partition's scope key, for a project.</summary>
    public string? Scope { get; }

    /// <summary>The parent, for an organization.</summary>
    public string? Parent { get; }

    /// <summary>The values of <see cref="LeveeAssistantOptions.BoundInputs"/> these tools fill, by wire name: never changed once made.</summary>
    internal IReadOnlyDictionary<string, JsonElement> Inputs { get; }

    /// <summary>
    /// No place: the operations whose input names no scope (a person's own, unscoped ones, and a staff member's across the
    /// platform, which may reach any project). A chat bound to a project uses that project's tools.
    /// </summary>
    public static AssistantPlace None { get; } = new(null, null, Empty);

    /// <summary>A project: the operations whose input names a partition's scope, each held to <paramref name="scope"/>.</summary>
    public static AssistantPlace Project(string scope) => new(Checked(scope, nameof(scope)), null, Empty);

    /// <summary>An organization: the operations at a parent's level whose input names it, each held to <paramref name="parent"/>.</summary>
    public static AssistantPlace Organization(string parent) => new(null, Checked(parent, nameof(parent)), Empty);

    /// <summary>This place, with <paramref name="value"/> filled into <paramref name="input"/> for every tool that takes it (<see cref="LeveeAssistantOptions.BoundInputs"/>).</summary>
    public AssistantPlace With(string input, object? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(input);
        return new(Scope, Parent, new Dictionary<string, JsonElement>(Inputs, StringComparer.OrdinalIgnoreCase)
        {
            [input] = value is JsonElement element ? element.Clone() : JsonSerializer.SerializeToElement(value, LeveeJson.Options),
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase));
    }

    internal ListingPlace? Held => Scope is { } scope ? ListingPlace.InScope(scope) : Parent is { } parent ? ListingPlace.AtParent(parent) : null;

    private static string Checked(string key, string name) =>
        string.IsNullOrWhiteSpace(key) ? throw new ArgumentException("A place names a key.", name) : key;
}

/// <summary>
/// A signed-in person's operations as tools for the app's chat assistant. Making them grants nothing: each call goes through
/// the ordinary pipeline as the person, judged afresh, and audited; a refusal is the model's to read.
/// </summary>
public sealed class LeveeAssistant
{
    private readonly IServiceProvider _services;
    private readonly LeveeAssistantOptions _options;

    internal LeveeAssistant(IServiceProvider services, LeveeAssistantOptions options) => (_services, _options) = (services, options);

    /// <summary>
    /// In a web: the tools of whoever the web's <see cref="LeveeClient"/> sends as (the signed-in person's session) at
    /// <paramref name="place"/>, listed as the platform lists them that person there, each call sent to the platform's
    /// <c>/ops</c> on that session. Make them for each request: the session is that request's.
    /// </summary>
    public Task<Result<IReadOnlyList<AIFunction>>> ToolsAsync(AssistantPlace place, CancellationToken ct)
    {
        var client = _services.GetService<LeveeClient>()
            ?? throw new InvalidOperationException("ToolsAsync(place, ct) sends through the web's LeveeClient, and there's none. Fix: register it, AddLeveeClient(LeveeWebCatalog.Catalog, http => http.BaseAddress = <YourPlatformUri>); in a Host, ToolsAsync(<yourPrincipal>, place, ct) sends through the Dispatcher.");
        return MakeAsync(new ClientWire(client), place, ct);
    }

    /// <summary>
    /// In a Host: <paramref name="person"/>'s tools at <paramref name="place"/>, listed as <c>GET /ops</c> lists them, each call
    /// sent through the <see cref="Dispatcher"/> as them. Its audit's entry is <c>assistant</c>.
    /// </summary>
    public Task<Result<IReadOnlyList<AIFunction>>> ToolsAsync(Principal person, AssistantPlace place, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(person);
        var dispatcher = _services.GetService<Dispatcher>()
            ?? throw new InvalidOperationException("ToolsAsync(person, place, ct) sends through the Dispatcher, and there's none: this isn't a Host. Fix: in a web, ToolsAsync(place, ct) sends through its LeveeClient.");
        return MakeAsync(new DispatcherWire(dispatcher, person), place, ct);
    }

    private async Task<Result<IReadOnlyList<AIFunction>>> MakeAsync(IAssistantWire wire, AssistantPlace place, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(place);
        var log = _services.GetService<ILoggerFactory>()?.CreateLogger("Levee.Assistant");
        var candidates = wire.Catalog.All
            .Where(d => OperationTools.Callable(d) && Places.AppliesAt(d, place) && (_options.Include?.Invoke(d) ?? true))
            .ToList();
        var listed = await wire.ListedAsync(place, candidates, ct);
        if (!listed.IsSuccess)
        {
            return listed.Error;
        }
        var functions = listed.Value.Select(d => OperationFunction.Make(d, place, _options, wire, log)).ToList();
        OperationTools.RefuseClash(functions, f => f.Name, f => f.Descriptor, "assistant");
        return functions.Select(f => _options.RequiresApproval?.Invoke(f.Descriptor) == true ? new ApprovalRequiredAIFunction(f) : (AIFunction)f).ToList();
    }
}

[Brief("A chat assistant that does what the signed-in person may do",
    Shape = "AddLeveeAssistant() once, then per request await assistant.ToolsAsync(AssistantPlace.Project(<yourScopeKey>), ct) in a web (its LeveeClient's session), or ToolsAsync(<yourPrincipal>, place, ct) in a Host, handed to the app's IChatClient as ChatOptions.Tools; approval is o.RequiresApproval, the model, prompt, page and conversations the app's.",
    Index = "`AddLeveeAssistant()`, then `LeveeAssistant.ToolsAsync(place, ct)`",
    Doc = "docs/assistant.md#You write")]
public static class LeveeAssistantServiceCollectionExtensions
{
    /// <summary>A <see cref="LeveeAssistant"/>, every option defaulted unless <paramref name="configure"/> sets it.</summary>
    public static IServiceCollection AddLeveeAssistant(this IServiceCollection services, Action<LeveeAssistantOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new LeveeAssistantOptions();
        configure?.Invoke(options);
        services.TryAddScoped(provider => new LeveeAssistant(provider, options));
        return services;
    }
}
