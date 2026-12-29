namespace Levee;

/// <summary>
/// The operations an MCP projection exposes, by tool name, as it exposes them: what Levee.Identity names the access words of
/// when a delegate's token wasn't consented to a tool it calls, or to words it hands out.
/// </summary>
internal interface IProjectedTools
{
    ProjectedTool? Find(string tool);
}

/// <summary>An operation as a tool, and the inputs the model fills that carry access words it hands out (<see cref="HandsOutAccessAttribute"/>).</summary>
internal sealed record ProjectedTool(OperationDescriptor Descriptor, IReadOnlyList<HandedOut> HandsOut);

/// <summary>An input carrying access words the operation hands out, by its name on the wire: a list of them, or one.</summary>
internal sealed record HandedOut(string Wire, bool Collection)
{
    /// <summary>
    /// <paramref name="input"/>'s marked members, by their wire names, but those the server binds (<paramref name="bound"/>): the
    /// model's value there is never the one the call carries. A mark on anything but a string or a collection of strings throws.
    /// </summary>
    public static IReadOnlyList<HandedOut> Of(Type input, IReadOnlyCollection<string> bound)
    {
        List<HandedOut> marked = [];
        foreach (var property in LeveeJson.Options.GetTypeInfo(input).Properties)
        {
            if (property.AttributeProvider?.IsDefined(typeof(HandsOutAccessAttribute), inherit: false) != true
                || bound.Contains(property.Name, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }
            marked.Add(property.PropertyType == typeof(string) ? new(property.Name, Collection: false)
                : property.PropertyType.IsAssignableTo(typeof(IEnumerable<string>)) ? new(property.Name, Collection: true)
                : throw new InvalidOperationException(
                    $"[HandsOutAccess] marks {input.Name}.{(property.AttributeProvider as System.Reflection.MemberInfo)?.Name ?? property.Name}, a {property.PropertyType.Name}: "
                    + "it marks the access words an operation hands out. Fix: put it on an IReadOnlyList<string> of them, or a string naming one."));
        }
        return marked;
    }
}
