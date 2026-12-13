using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Levee.Cli;

/// <summary>dev's verbs that read the checkout's collector: each a client of the dev running in the checkout, never of a Host.</summary>
internal static class DevVerbs
{
    public static async Task<int> TraceAsync(Args args, string directory, TextWriter output, CancellationToken ct)
    {
        using var client = DevClient.Open(directory);
        await output.WriteLineAsync(Dev.Indented(await client.GetAsync($"/traces?last={Last(args)}", ct)));
        return 0;
    }

    public static async Task<int> InboxAsync(Args args, string directory, TextWriter output, CancellationToken ct)
    {
        using var client = DevClient.Open(directory);
        await output.WriteLineAsync(Dev.Indented(await client.GetAsync($"/sends?last={Last(args)}", ct)));
        return 0;
    }

    /// <summary>A launch URL for a browser, opened where there's one to open it in, and said either way.</summary>
    public static async Task<int> UiAsync(Args args, string directory, TextWriter output, CancellationToken ct)
    {
        using var client = DevClient.Open(directory);
        var url = JsonDocument.Parse(await client.PostAsync("/launch", null, ct)).RootElement.GetProperty("url").GetString()!;
        await output.WriteLineAsync($"Opening {url} (good once, for a minute).");
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            await output.WriteLineAsync("No browser opened it: open the URL above.");
        }
        return 0;
    }

    public static Func<Args, Cli.Call, Task<int>> NotYet(string verb) => (_, _) =>
        throw new CliException($"dotnet levee dev {verb} isn't built in this version of Levee.");

    private static string Last(Args args) =>
        args.Option("last") is not { } last ? "50"
        : int.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n.ToString(CultureInfo.InvariantCulture)
        : throw new CliException($"--last {last} isn't a count. Fix: --last 20.");
}
