using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace Levee.Docs.Tests;

/// <summary>
/// The modules Levee ships, as each package's metadata declares them, read without running any module's code: the module
/// pages' facts are rendered from this, so a module is added in its package and the pages regenerated, never edited.
/// </summary>
internal static class Modules
{
    /// <param name="Package">The module's package id.</param>
    /// <param name="Id">Its name, as <see cref="LeveeModuleAttribute"/> declares it.</param>
    /// <param name="Schema">Its schema's version; 0 for none.</param>
    /// <param name="HostSide">The package declaring <see cref="LeveeModuleHostAttribute"/> for it, if any.</param>
    /// <param name="Jobs">Its module contributes work at Oxbow's builder.</param>
    /// <param name="Provides">The ports of core it provides, by type name.</param>
    /// <param name="Activation">Its Host side's <c>Add…</c> extensions, as markdown, each with what it extends.</param>
    /// <param name="Mapping">Its Host side's <c>Map…</c> extensions, as markdown.</param>
    public sealed record Shipped(string Package, string Id, int Schema, string? HostSide, bool Jobs, IReadOnlyList<string> Provides,
        IReadOnlyList<string> Activation, IReadOnlyList<string> Mapping);

    // By name: the interface is internal to Levee.Oxbow, and this reads metadata alone.
    private const string JobsModule = "Levee.Oxbow.IJobsModule";

    // What LEVEE196 takes as activation (a scheme's on the authentication builder), by exact type, and as mapping, on a type
    // that is or implements one (WebApplication is both).
    private static readonly string[] Activated = ["Microsoft.Extensions.DependencyInjection.IServiceCollection", "Microsoft.AspNetCore.Authentication.AuthenticationBuilder"];
    private static readonly string[] Mapped = ["Microsoft.AspNetCore.Routing.IEndpointRouteBuilder", "Microsoft.AspNetCore.Builder.IApplicationBuilder"];

    public static IReadOnlyList<Shipped> All { get; } = [.. Read().OrderBy(m => m.Package, StringComparer.Ordinal)];

    /// <summary>docs/module-capabilities.md's facts: each module, its schema, its Host side, its jobs and what it provides.</summary>
    public static string CapabilitiesTable()
    {
        var text = new StringBuilder("| Package | Module | Schema | Host side | Oxbow jobs | Provides |\n|---|---|---|---|---|---|\n");
        foreach (var m in All)
        {
            text.Append(CultureInfo.InvariantCulture, $"| `{m.Package}` | `{m.Id}` | {Schema(m)} | {Code(m.HostSide)} | {(m.Jobs ? "✓" : "·")} | {Codes(m.Provides)} |\n");
        }
        return text.ToString();
    }

    /// <summary>docs/modules.md's list: each module, its schema's version, and where it has one, its Host side and what a Host calls of it.</summary>
    public static string ModulesTable()
    {
        var text = new StringBuilder("| Module | Its schema | Its Host side | Activated with | Mapped with |\n|---|---|---|---|---|\n");
        foreach (var m in All)
        {
            text.Append(CultureInfo.InvariantCulture, $"| `{m.Package}` | {Schema(m)} | {Code(m.HostSide)} | {Listed(m.Activation)} | {Listed(m.Mapping)} |\n");
        }
        return text.ToString();
    }

    private static string Schema(Shipped m) => m.Schema == 0 ? "none" : m.Schema.ToString(CultureInfo.InvariantCulture);

    private static string Code(string? value) => value is null ? "·" : $"`{value}`";

    private static string Codes(IReadOnlyList<string> values) => Listed([.. values.Select(v => $"`{v}`")]);

    private static string Listed(IReadOnlyList<string> values) => values.Count == 0 ? "·" : string.Join(", ", values);

    private static IEnumerable<Shipped> Read()
    {
        var hosts = Inventory.Packages.Where(p => p.Library)
            .SelectMany(p => Inventory.Attributes(p.Project, typeof(LeveeModuleHostAttribute)).Select(a => (Module: (string)a[0].Value!, p.Project)))
            .ToDictionary(h => h.Module, h => h.Project, StringComparer.Ordinal);
        foreach (var package in Inventory.Packages.Where(p => p.Group == Inventory.Group.Module))
        {
            var declared = Assembly.Load(package.Project).GetCustomAttributesData().Single(a => a.AttributeType == typeof(LeveeModuleAttribute));
            var module = (Type)declared.ConstructorArguments[0].Value!;
            var id = (string)declared.ConstructorArguments[1].Value!;
            var provides = declared.NamedArguments.Where(n => n.MemberName == nameof(LeveeModuleAttribute.Provides))
                .SelectMany(n => (IEnumerable<CustomAttributeTypedArgument>)n.TypedValue.Value!).Select(v => ((Type)v.Value!).Name).Order(StringComparer.Ordinal).ToList();
            var host = hosts.GetValueOrDefault(id);
            var extensions = host is null ? [] : Extensions(host);
            yield return new Shipped(package.Id, id, (int)declared.ConstructorArguments[2].Value!, host,
                module.GetInterfaces().Any(i => i.FullName == JobsModule), provides,
                [.. extensions.Where(e => e.Name.StartsWith("Add", StringComparison.Ordinal) && Activated.Contains(e.Extends.FullName)).Select(e => Signature(e.Name, e.Extends))],
                [.. extensions.Where(e => e.Name.StartsWith("Map", StringComparison.Ordinal) && Maps(e.Extends)).Select(e => Signature(e.Name, e.Extends))]);
        }
    }

    public static bool Maps(Type extends) => Mapped.Contains(extends.FullName) || extends.GetInterfaces().Any(i => Mapped.Contains(i.FullName));

    /// <summary>The public extension methods an assembly declares, each once by name, with the type it extends.</summary>
    private static List<(string Name, Type Extends)> Extensions(string assembly) =>
        [.. Assembly.Load(assembly).GetExportedTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(m => m.IsDefined(typeof(ExtensionAttribute)))
            .Select(m => (Name: m.IsGenericMethodDefinition ? $"{m.Name}<{string.Join(", ", m.GetGenericArguments().Select(a => a.Name))}>" : m.Name,
                Extends: m.GetParameters()[0].ParameterType))
            .Distinct()
            .OrderBy(e => e.Name, StringComparer.Ordinal)];

    private static string Signature(string name, Type extends) => $"`{name}` on `{extends.Name}`";
}
