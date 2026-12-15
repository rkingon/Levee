namespace Levee;

/// <summary>
/// A need an app meets, and the shape this type gives it. <c>dotnet levee brief</c> reads it from the assemblies the tool
/// ships, and in an app from every project and package its Hosts build with, so an agent working in the app reads a
/// module's shapes beside Levee's.
/// </summary>
/// <param name="need">What the app needs, in its own words, not Levee's: "An edit two people may make at once". Briefs
/// naming the same need are one entry, Levee's and the app's, printed by <c>dotnet levee brief --need</c> and the name the
/// index gives it.</param>
[Brief("A part of the app built apart (a module), or one other code uses one way",
    Shape = "A module: Contracts, Domain, Application and Adapters projects, composed by one reference to its Adapters (from the context's project if it has tables, else the root); its pages a HostPart project the Host maps, app.Map<YourPart>(<YourCaller>). [Brief(\"<YourNeed>\", Shape = \"<YourShape>\", Doc = \"<your/page.md#Your heading>\")] on a type others use; dotnet levee brief in the app lists it.",
    Index = "a module's projects by one reference, its `HostPart` mapped; `[Brief(...)]` on its types",
    Doc = "docs/modules.md#You write")]
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface | AttributeTargets.Struct | AttributeTargets.Enum, AllowMultiple = true, Inherited = false)]
public sealed class BriefAttribute(string need) : Attribute
{
    /// <summary>What the app needs, in its own words.</summary>
    public string Need { get; } = need;

    /// <summary>What to write, in a sentence an agent can act on.</summary>
    public required string Shape { get; init; }

    /// <summary>
    /// Where it's documented. Levee's: a page and one of its headings (<c>docs/jobs.md#Scheduled work</c>), a page alone, or a
    /// rule (<c>LEVEE021</c>). An app's: a file in the app, relative to its root (where its solution is), and a heading, or a
    /// rule.
    /// </summary>
    public required string Doc { get; init; }

    /// <summary>
    /// The brief's index row, in markdown: what to write, short enough for one line (<c>`[ProviderAction("name",
    /// Acts.ByKey)]`</c>). The type's own name when unset, which is enough only where the name is what's written.
    /// </summary>
    public string? Index { get; init; }
}
