namespace Levee.Cli;

/// <summary><c>dotnet levee diagram</c>: a Host's architecture, read from its build, as Mermaid, as the model itself, or as what changed since a git ref.</summary>
internal static class DiagramCommand
{
    private static readonly string[] Formats = ["json", "mermaid", "c4"];

    public static async Task<int> RunAsync(Args args, string workingDirectory, TextWriter output, TextWriter error, CancellationToken ct)
    {
        var formats = Formats.Where(args.Flag).ToList();
        if (args.Option("diff") is { } reference)
        {
            if (formats.Count > 0 || args.Option("view") is not null)
            {
                throw new CliException($"--diff prints what changed since {reference}, as markdown: no picture or model beside it. Fix: drop {(formats.Count > 0 ? $"--{formats[0]}" : "--view")}.");
            }
            return await DiagramDiff.AgainstAsync(args, reference, workingDirectory, output, error, ct);
        }
        if (formats.Count > 1)
        {
            throw new CliException($"--{formats[0]} and --{formats[1]} are each the whole output. Fix: one of --json, --mermaid or --c4.");
        }
        var format = formats is [var one] ? one : "mermaid";
        var view = args.Option("view");
        if (view is not null && format != "mermaid")
        {
            throw new CliException(format == "json"
                ? "--json is the whole model, every view's facts in it. Fix: drop --view, or draw one: dotnet levee diagram --view <view>."
                : "--c4 is one picture, of the containers. Fix: drop --view, or draw a view as a flowchart: dotnet levee diagram --view <view>.");
        }
        if (view is not null && !ArchMermaid.Views.Contains(view, StringComparer.Ordinal))
        {
            throw new CliException($"There's no view {view}. Fix: --view {string.Join(", --view ", ArchMermaid.Views)}.");
        }
        var model = await ArchModelReader.ReadAsync(args.Count > 0 ? args.Positional(0, "the host") : null, workingDirectory, args.Flag("no-build"), ct);
        await output.WriteAsync(format switch
        {
            "json" => ArchModelJson.Serialize(model),
            "c4" => ArchMermaid.C4(model),
            _ => ArchMermaid.Render(model, view ?? "modules"),
        });
        return 0;
    }
}
