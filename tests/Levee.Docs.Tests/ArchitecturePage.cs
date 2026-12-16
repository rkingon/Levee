using System.Globalization;
using System.Reflection;
using System.Text;
using Levee.Cli;

namespace Levee.Docs.Tests;

/// <summary>The docs' examples drawn as <c>dotnet levee diagram</c> draws an app, from the build the solution made of them.</summary>
internal static class ArchitecturePage
{
    private static readonly (string View, string Heading, string Says)[] Views =
    [
        ("modules", "Modules", "Each module's projects, the ports they declare and the adapters implementing them, and the vendors their builds declare."),
        ("roles", "Roles", "Each project in its role, each arrow a reference: the shape [the roles](roles.md) hold every build to."),
        ("operations", "Operations", "What the Host serves, by the assembly declaring each, and the clients whose projects reference them."),
        ("data", "Data", "Each table the migrations make and the isolation they install, a dashed one where it isn't proved; each child to its root."),
    ];

    public static async Task<string> RenderAsync(CancellationToken ct)
    {
        // The configuration this test was built in is the one the solution's build put the examples in.
        var configuration = typeof(ArchitecturePage).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "Debug";
        var model = await ArchModelReader.ReadAsync(Repo.Path("docs", "Examples", "Examples.Host", "Examples.Host.csproj"), Repo.Root, noBuild: true, ct,
            [$"-p:Configuration={configuration}"]);
        var text = new StringBuilder($"""
            # The examples' architecture

            <!-- generated from docs/Examples' build, as dotnet levee diagram draws it, by tests/Levee.Docs.Tests: {Repo.Rewrite}. -->

            The app every guide's code comes from, drawn by `dotnet levee diagram` from its build: what the build declares, and
            its migrations as compiled. What the build doesn't prove isn't drawn: who the access policy lets call an operation,
            which adapter a setting chooses, what a handler writes. `dotnet levee diagram --json` has each of those as unknown,
            with why. [The shape of an app](../shape.md#seen-whole) has how to draw your own.

            """);
        foreach (var (view, heading, says) in Views)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n## {heading}\n\n{says}\n\n```mermaid\n{ArchMermaid.Render(model, view)}```\n");
        }
        text.Append(CultureInfo.InvariantCulture, $"\n## Containers\n\nWhat runs, the database its migrations make, and each vendor it declares, as C4.\n\n```mermaid\n{ArchMermaid.C4(model)}```\n");
        return text.ToString();
    }
}
