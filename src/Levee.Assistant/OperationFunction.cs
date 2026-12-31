using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace Levee.Assistant;

/// <summary>An operation as a tool: its call sent as the person, the place and the app's bound inputs filled over the model's.</summary>
internal sealed class OperationFunction : AIFunction
{
    private readonly AssistantPlace _place;
    private readonly IAssistantWire _wire;
    private readonly LeveeAssistantOptions _options;
    private readonly ILogger? _log;
    private readonly string[] _bound;
    private readonly HashSet<string> _takes;
    private readonly Dictionary<string, JsonElement> _values;

    private OperationFunction(OperationDescriptor descriptor, AssistantPlace place, LeveeAssistantOptions options, IAssistantWire wire, ILogger? log,
        string[] bound, HashSet<string> takes, Dictionary<string, JsonElement> values)
    {
        Descriptor = descriptor;
        (_place, _options, _wire, _log, _bound, _takes, _values) = (place, options, wire, log, bound, takes, values);
        Name = options.Name?.Invoke(descriptor) ?? OperationTools.Name(descriptor);
        Description = options.Description?.Invoke(descriptor) ?? OperationTools.Description(descriptor);
        JsonSchema = JsonSerializer.SerializeToElement(OperationTools.Schema(descriptor, bound));
    }

    public OperationDescriptor Descriptor { get; }

    public override string Name { get; }

    public override string Description { get; }

    public override JsonElement JsonSchema { get; }

    public override JsonSerializerOptions JsonSerializerOptions => LeveeJson.Options;

    /// <summary>
    /// The tool, its bound inputs read now (the place's carriers, then the app's), so a missing one fails as the tools are made,
    /// never as the model calls it.
    /// </summary>
    public static OperationFunction Make(OperationDescriptor descriptor, AssistantPlace place, LeveeAssistantOptions options, IAssistantWire wire, ILogger? log)
    {
        var takes = OperationTools.Inputs(descriptor);
        var values = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in options.BoundInputs.Where(takes.Contains))
        {
            values[name] = place.Inputs.TryGetValue(name, out var value) ? value
                : throw new InvalidOperationException($"{descriptor.Name} takes {name}, a bound input its place doesn't supply: every bound input is the app's to fill. "
                    + $"Fix: AssistantPlace.<YourPlace>.With(\"{name}\", <yourValue>), or leave {descriptor.Name} out with o.Include.");
        }
        List<string> bound = [.. options.BoundInputs];
        if (Places.Key(place) is { } key)
        {
            // One whose key no single member carries is left to the model, and refused below unless it names this place.
            if (Places.Carrying(descriptor, parent: place.Parent is not null) is { } carrier)
            {
                if (options.BoundInputs.Contains(carrier, StringComparer.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"{descriptor.Name}'s {carrier} carries its place, and is a bound input too: the place fills it. "
                        + $"Fix: take {carrier} out of o.BoundInputs; AssistantPlace.<YourPlace> fills it for every tool.");
                }
                // The place's own: whatever an app bound there is replaced by the place, as the model's is.
                values[carrier] = JsonSerializer.SerializeToElement(key, LeveeJson.Options);
                bound.Add(carrier);
            }
        }
        return new(descriptor, place, options, wire, log, [.. bound.Distinct(StringComparer.OrdinalIgnoreCase)], takes, values);
    }

    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        var sent = arguments.Select(a => KeyValuePair.Create(a.Key, a.Value is JsonElement element ? element : JsonSerializer.SerializeToElement(a.Value, LeveeJson.Options)));
        var input = OperationTools.Arguments(sent, _bound, _takes, _values, name => $"{name} has no value for {Descriptor.Name}.");
        // Read as the platform reads it, so a call whose input names another place than this one's is never sent.
        var read = ContractWire.ReadInput(Descriptor, input);
        if (!read.IsSuccess)
        {
            return Problem(read.Error);
        }
        string? named;
        try
        {
            named = Places.Named(read.Value, _place);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The app's getter failing on what the model sent: no place, so nothing's sent.
            return Problem(Error.Validation(LeveeErrors.ScopeMissing, $"{Descriptor.Name}'s input names no place this tool can read."));
        }
        if (Places.Key(_place) is { } key && named != key)
        {
            return Problem(Error.Forbidden(LeveeErrors.ScopeViolation, $"{Descriptor.Name} is held to {key}, and its input names another place."));
        }
        var result = await _wire.SendAsync(Descriptor, input, cancellationToken);
        if (!result.IsSuccess)
        {
            return Problem(result.Error);
        }
        if (_options.Render is not { } render)
        {
            return result.Value;
        }
        try
        {
            return render(Descriptor, result.Value) ?? result.Value;
        }
        catch (Exception e)
        {
            // Its JSON may hold what the app's rendering kept from the model (a key handed out once): never sent in its place.
            if (_log is not null)
            {
                RenderFailed(_log, Descriptor.Name, e);
            }
            return $"{Descriptor.Name} completed; its result couldn't be shown.";
        }
    }

    /// <summary>A refusal as the model reads it: the problem body <c>/ops</c> and MCP answer.</summary>
    private static JsonElement Problem(Error error) =>
        JsonSerializer.SerializeToElement(ProblemView.From(error, Activity.Current?.TraceId.ToHexString() ?? ActivityTraceId.CreateRandom().ToHexString()), LeveeJson.Options);

    private static readonly Action<ILogger, string, Exception?> RenderFailed =
        LoggerMessage.Define<string>(LogLevel.Error, new(1, "RenderFailed"), "Rendering {Operation}'s result failed; the model was told it completed");
}
