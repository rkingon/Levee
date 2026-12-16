using Levee.Cli;
using Microsoft.CodeAnalysis;

namespace Levee.Cli.Tests;

public sealed partial class CliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-cli-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static async Task<(int Code, string Output, string Error)> Run(string workingDirectory, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await Levee.Cli.Cli.RunAsync(args, output, error, workingDirectory);
        return (code, output.ToString(), error.ToString());
    }

    private string Read(params string[] path) => File.ReadAllText(Path.Combine([_dir, .. path]));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "Levee.slnx")))
        {
            dir = dir.Parent;
        }
        return dir.FullName;
    }

    public static TheoryData<string[]> EveryCommand() => [.. Levee.Cli.Cli.Commands.Select(c => c.Name.ToArray())];

    [Theory]
    [MemberData(nameof(EveryCommand))]
    public async Task Every_commands_help_prints_its_usage_and_runs_nothing(string[] command)
    {
        foreach (var asked in new[] { "--help", "-h" })
        {
            var (code, output, error) = await Run(_dir, [.. command, asked]);

            Assert.Equal((0, ""), (code, error));
            Assert.StartsWith($"Usage:\n  dotnet levee {string.Join(' ', command)}", output.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        }
        Assert.Empty(Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public async Task A_long_help_is_read_in_paragraphs_each_wrapped_on_its_own()
    {
        var (_, output, _) = await Run(_dir, "dev", "--help");
        var lines = output.ReplaceLineEndings("\n").Split('\n');

        Assert.All(lines.Where(line => line.StartsWith("      ", StringComparison.Ordinal)), line => Assert.True(line.Length <= 116, line));
        Assert.Contains("", lines[2..^1]);
        Assert.Contains(lines, line => line.StartsWith("      Database: a Host it runs in Development", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.StartsWith("      Stopping: ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_commands_first_word_alone_with_help_prints_each_it_names_and_an_options_value_is_never_help()
    {
        var (code, output, _) = await Run(_dir, "generate", "--help");
        var (asValue, _, error) = await Run(_dir, "generate", "operation", "notes.add", "AddNote", "--summary", "--help");

        Assert.Equal(0, code);
        Assert.Contains("dotnet levee generate web", output, StringComparison.Ordinal);
        Assert.Contains("dotnet levee generate operation", output, StringComparison.Ordinal);
        Assert.Contains("dotnet levee generate adapter", output, StringComparison.Ordinal);
        Assert.Contains("dotnet levee generate live", output, StringComparison.Ordinal);
        Assert.Equal(1, asValue);
        Assert.Contains("--access is required", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_version_is_printed_by_its_command_and_by_the_flag_dotnet_tools_take()
    {
        var (code, output, error) = await Run(_dir, "--version");

        Assert.Equal((0, ""), (code, error));
        Assert.Equal($"{Levee.Cli.Cli.Version}\n", output.ReplaceLineEndings("\n"));
        Assert.Equal(output, (await Run(_dir, "version")).Output);
    }

    [Theory]
    [InlineData("db", "isolate", "notes; drop table x", "tenant")]
    [InlineData("db", "isolate", "a.b.c", "tenant")]
    [InlineData("db", "share", "billing.\"plans\"")]
    [InlineData("db", "isolate", "Tickets", "Team Id")]
    [InlineData("db", "isolate", "Tickets\n", "TeamId")]
    [InlineData("db", "isolate", "Tickets", "TeamId", "--schema", "Levee")]
    [InlineData("db", "grants", "App")]
    [InlineData("db", "roles", "app; drop role x")]
    [InlineData("db", "nope")]
    [InlineData("nope")]
    public async Task Bad_input_is_refused(params string[] args)
    {
        Assert.Equal(1, (await Run(_dir, args)).Code);
    }
}
