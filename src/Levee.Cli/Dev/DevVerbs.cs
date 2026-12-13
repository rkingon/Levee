using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Levee.Cli;

/// <summary>dev's verbs that read the checkout's collector: each a client of the dev running in the checkout, never of a Host.</summary>
internal static class DevVerbs
{
    /// <summary>
    /// The calls the Hosts made, newest first (<c>--last</c>, <c>--operation</c>, <c>--refused</c> for every call that didn't end
    /// ok), or one call whole by its id, with the attempts of what it enqueued; <c>--json</c> as the collector serves them.
    /// </summary>
    public static async Task<int> TraceAsync(Args args, string directory, TextWriter output, CancellationToken ct, TimeZoneInfo? zone = null)
    {
        var named = args.Positionals(1);
        if (named.Count > 1)
        {
            throw new CliException($"dotnet levee dev trace takes one call's id at most, not {string.Join(" ", named)}.");
        }
        var json = args.Flag("json");
        using var client = DevClient.Open(directory);
        if (named is [var callId])
        {
            if (!IsCallId(callId))
            {
                throw new CliException($"{callId} isn't a call's id. Fix: copy one from dotnet levee dev trace: 32 lowercase hex digits.");
            }
            var one = await client.GetAsync($"/traces/{callId}", ct);
            var linked = await client.GetAsync($"/traces?last=1000&linked={callId}", ct);
            await output.WriteLineAsync(json
                ? Dev.Indented(one)
                : DevTraceText.One(Read<DevTrace>(one), Read<List<DevTrace>>(linked), zone ?? TimeZoneInfo.Local));
            return 0;
        }
        var query = $"/traces?last={Last(args)}";
        if (args.Option("operation") is { } operation)
        {
            query += $"&operation={Uri.EscapeDataString(operation)}";
        }
        if (args.Flag("refused"))
        {
            query += "&status=refused,failed";
        }
        var listed = await client.GetAsync(query, ct);
        await output.WriteLineAsync(json ? Dev.Indented(listed) : DevTraceText.List(Read<List<DevTrace>>(listed), zone ?? TimeZoneInfo.Local));
        return 0;
    }

    internal static bool IsCallId(string id) => id.Length == 32 && id.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    private static T Read<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, DevJson.Served) ?? throw new CliException("The collector answered nothing to read.");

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
