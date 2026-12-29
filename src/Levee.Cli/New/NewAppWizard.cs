namespace Levee.Cli;

/// <summary>What the app is made of beyond its name.</summary>
internal sealed record NewAppShape(bool Http = true, bool Mcp = false, bool Jobs = true, bool Composition = false, bool Tool = false, bool ApiAccess = false,
    bool SignIn = false, bool Emails = false)
{
    public string Surface => (Http, Mcp) switch
    {
        (true, true) => "both",
        (false, true) => "mcp",
        _ => "http",
    };

    public static (bool Http, bool Mcp) ParseSurface(string value) => value switch
    {
        "http" => (true, false),
        "mcp" => (false, true),
        "both" => (true, true),
        _ => throw new CliException($"'{value}' isn't a surface. Fix: --surface http, mcp or both."),
    };
}

/// <summary>Each of <c>new</c>'s choices, null where neither a flag nor an answer gave it.</summary>
internal sealed record NewAppChoices(string? Name, string? Surface, bool? Jobs, bool? Composition, bool? Tool, string? Output, string? PackageSource, bool? Build,
    IReadOnlyList<string>? Webs = null, bool? ApiAccess = null, bool? SignIn = null, bool? Emails = null)
{
    /// <summary>The webs' names, checked as generate web checks one, each named once.</summary>
    public static IReadOnlyList<string> CheckWebs(IReadOnlyList<string> webs)
    {
        foreach (var web in webs)
        {
            if (!WebName().IsMatch(web) || web == "Web")
            {
                throw new CliException($"'{web}' isn't a web's name. Fix: one PascalCase word for what it serves, other than Web (the shared project's): --web Site --web Admin.");
            }
        }
        if (webs.GroupBy(w => w, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            throw new CliException($"--web {twice.Key} is named twice. Fix: name each web once.");
        }
        return webs;
    }

    private static System.Text.RegularExpressions.Regex WebName() => new("^[A-Z][A-Za-z0-9]*$", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1));

    public static NewAppChoices From(Args args, string workingDirectory)
    {
        if (args.Flag("jobs") && args.Flag("no-jobs"))
        {
            throw new CliException("--jobs and --no-jobs say opposite things. Fix: pass one.");
        }
        if (args.Flag("ask") && args.Flag("defaults"))
        {
            throw new CliException("--ask asks every question and --defaults asks none. Fix: pass one.");
        }
        var surface = args.Option("surface");
        if (surface is not null)
        {
            NewAppShape.ParseSurface(surface);
        }
        return new(
            args.Count > 0 ? args.Positional(0, "the app's name") : null,
            surface,
            args.Flag("no-jobs") ? false : args.Flag("jobs") ? true : null,
            args.Flag("composition") ? true : null,
            args.Flag("tool") ? true : null,
            args.Option("output"),
            Feed(args.Option("package-source"), workingDirectory),
            args.Flag("no-build") ? false : null,
            args.Options("web") is { Count: > 0 } webs ? CheckWebs(webs) : null,
            args.Flag("api-access") ? true : null,
            args.Flag("sign-in") ? true : null,
            args.Flag("emails") ? true : null);
    }

    /// <summary>Every choice not made, its default; the name has none.</summary>
    public NewAppChoices WithDefaults() => new(
        Name ?? throw new CliException("Missing the app's name. Fix: dotnet levee new <Name> (Acme.Billing), or run it in a terminal to be asked."),
        Surface ?? "http", Jobs ?? true, Composition ?? false, Tool ?? false, Output, PackageSource, Build ?? true, Webs ?? [], ApiAccess ?? false, SignIn ?? false, Emails ?? false);

    public NewAppShape Shape
    {
        get
        {
            var (http, mcp) = NewAppShape.ParseSurface(Surface ?? "http");
            // API access's tables and sign-in's store are set up by the owner's Tool, every deploy: an app composing either has one.
            return new(http, mcp, Jobs ?? true, Composition ?? false, Tool == true || ApiAccess == true || SignIn == true, ApiAccess ?? false, SignIn ?? false, Emails ?? false);
        }
    }

    /// <summary>
    /// A local feed as an absolute path, whether or not it's there yet: the app's nuget.config reads a relative one from its
    /// own directory, and a command printed to run again may run elsewhere. A URL as given.
    /// </summary>
    public static string? Feed(string? source, string workingDirectory) =>
        source is null || source.Contains("://", StringComparison.Ordinal) ? source : Path.GetFullPath(source, workingDirectory);

    /// <summary>
    /// The same choices as flags alone, quoted for <paramref name="powerShell"/> or a POSIX shell: what was asked for is never
    /// asked again. A feed is the tool's source too, so the command finds the tool where it found the packages.
    /// </summary>
    public string Command(bool? powerShell = null)
    {
        var shell = powerShell ?? Shell.PowerShell;
        string Quote(string value) => Shell.Quote(value, shell);
        List<string> parts = ["dotnet", "tool", "exec", $"Levee.Cli@{Cli.Version}"];
        if (PackageSource is not null)
        {
            parts.Add($"--add-source {Quote(PackageSource)}");
        }
        parts.AddRange(["new", Quote(Name!)]);
        if (Surface is not null and not "http")
        {
            parts.Add($"--surface {Surface}");
        }
        if (Jobs == false)
        {
            parts.Add("--no-jobs");
        }
        if (Composition == true)
        {
            parts.Add("--composition");
        }
        if (Tool == true)
        {
            parts.Add("--tool");
        }
        if (ApiAccess == true)
        {
            parts.Add("--api-access");
        }
        if (SignIn == true)
        {
            parts.Add("--sign-in");
        }
        if (Emails == true)
        {
            parts.Add("--emails");
        }
        parts.AddRange((Webs ?? []).Select(w => $"--web {w}"));
        if (Output is not null)
        {
            parts.Add($"--output {Quote(Output)}");
        }
        if (PackageSource is not null)
        {
            parts.Add($"--package-source {Quote(PackageSource)}");
        }
        if (Build == false)
        {
            parts.Add("--no-build");
        }
        return string.Join(' ', parts);
    }

}

/// <summary>
/// <c>new</c>'s questions, on a terminal only: what a flag didn't say, each shown with its flag, then the command that says
/// it all. Plain lines, read and written, so it needs no package and works over any terminal, a remote one included.
/// </summary>
internal static class NewAppWizard
{
    /// <summary>
    /// Asked on a terminal when the name is missing, or with <c>--ask</c>; never without one (an agent, CI) or with
    /// <c>--defaults</c>.
    /// </summary>
    public static bool Wanted(Args args, NewAppChoices given, TextReader? terminal)
    {
        if (args.Flag("ask") && terminal is null)
        {
            throw new CliException("--ask asks on a terminal, and this isn't one. Fix: pass the flags instead (dotnet levee help).");
        }
        return terminal is not null && !args.Flag("defaults") && (args.Flag("ask") || given.Name is null);
    }

    public static NewAppChoices Ask(NewAppChoices given, TextReader input, TextWriter output, string workingDirectory)
    {
        output.WriteLine($"Levee {Cli.Version}: a new app. Each question names its flag; Enter takes the default.");
        output.WriteLine();
        var name = given.Name ?? Ask(input, output, "The app's name, PascalCase and dotted, as Acme.Billing", "<Name>", null,
            a => NewApp.IsAppName(a) ? a : null, "PascalCase segments, dotted: Acme.Billing");
        var surface = given.Surface ?? Ask(input, output, "What it serves: http (the catalog at /ops), mcp (a tool per operation, for agents) or both",
            "--surface", "http", a => a is "http" or "mcp" or "both" ? a : null, "http, mcp or both");
        var jobs = given.Jobs ?? YesNo(input, output, "Jobs on Oxbow, committed with the operation that enqueues them?", "--jobs | --no-jobs", true);
        var composition = given.Composition ?? YesNo(input, output, "A Composition project, the registration every Host shares?", "--composition", false);
        var apiAccess = given.ApiAccess ?? YesNo(input, output, "API access, the API keys and OAuth clients a tenant issues (Levee.ApiAccess, installed by a Tool)?", "--api-access", false);
        var signIn = given.SignIn ?? YesNo(input, output, "Sign-in, people signing in through the Host (Levee.Identity, its store set up by a Tool)?", "--sign-in", false);
        var emails = given.Emails ?? YesNo(input, output, "Emails as Razor components (Mailboat), each held to a snapshot?", "--emails", false);
        var tool = given.Tool ?? (apiAccess || signIn ? true : YesNo(input, output, "A Tool project, the process that migrates as the database's owner?", "--tool", false));
        var webs = given.Webs ?? Webs(Ask(input, output, "Webs it serves, each a process of pages (Site, Admin), or none", "--web", "none",
            a => Webs(a) is not null ? a : null, "none, or PascalCase names, as Site, Admin"))!;
        var where = given.Output ?? Ask(input, output, "Where", "--output", $".{Path.DirectorySeparatorChar}{name}",
            a => !File.Exists(Path.GetFullPath(a, workingDirectory)) ? a : null, "a directory: a new one, or one whose files the app's don't collide with");
        var source = given.PackageSource ?? Ask(input, output, "A package source beside nuget.org (a local feed), or none", "--package-source", "none",
            a => a, null);
        var build = given.Build ?? YesNo(input, output, "Restore the pinned tool and build it now?", "--no-build skips", true);

        var defaultOutput = Path.GetFullPath(name, workingDirectory);
        var chosen = new NewAppChoices(name, surface, jobs, composition, tool,
            Path.GetFullPath(where, workingDirectory) == defaultOutput ? null : where,
            source == "none" ? null : NewAppChoices.Feed(source, workingDirectory), build, webs, apiAccess, signIn, emails);
        output.WriteLine();
        output.WriteLine("The same, without the questions:");
        output.WriteLine($"  {chosen.Command()}");
        output.WriteLine();
        return chosen;
    }

    /// <summary>The webs an answer names (Site, Admin; none for none), or null for one that names none rightly.</summary>
    private static IReadOnlyList<string>? Webs(string answer)
    {
        if (answer.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }
        try
        {
            return NewAppChoices.CheckWebs(answer.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries));
        }
        catch (CliException)
        {
            return null;
        }
    }

    private static bool YesNo(TextReader input, TextWriter output, string question, string flag, bool yes) =>
        Ask(input, output, question, flag, yes ? "Y/n" : "y/N", a => a.ToUpperInvariant() switch
        {
            "Y/N" => yes ? "y" : "n",
            "Y" or "YES" => "y",
            "N" or "NO" => "n",
            _ => null,
        }, "y or n") == "y";

    /// <summary>Asked until the answer is one it takes; the input ending stops <c>new</c> before anything is written.</summary>
    private static string Ask(TextReader input, TextWriter output, string question, string flag, string? fallback, Func<string, string?> take, string? expected)
    {
        while (true)
        {
            output.Write($"{question} ({flag}){(fallback is null ? "" : $" [{fallback}]")}: ");
            output.Flush();
            var answer = input.ReadLine()?.Trim()
                ?? throw new CliException($"The input ended before {flag} was answered; nothing was written. Fix: pass the flags instead (dotnet levee help).");
            if (answer.Length == 0 && fallback is not null)
            {
                answer = fallback;
            }
            if (answer.Length > 0 && take(answer) is { } taken)
            {
                return taken;
            }
            output.WriteLine($"  Expected {expected ?? "an answer"}.");
        }
    }
}

/// <summary>A command's words as the shell it's printed for reads them back.</summary>
internal static class Shell
{
    // PowerShell sets PSModulePath for what it runs; Windows sets it for everything, and PowerShell is its terminal's shell.
    public static bool PowerShell { get; } = OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("PSModulePath") is not null;

    public static string Quote(string value, bool? powerShell = null) => (powerShell ?? PowerShell)
        ? value.Length > 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '/' or '\\' or ':')
            ? value
            : $"'{value.Replace("'", "''", StringComparison.Ordinal)}'"
        // Nothing a POSIX shell (zsh's globs and = expansion included) reads as anything but itself goes bare.
        : value.Length > 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '/' or '@' or '+' or ':' or ',')
            ? value
            : $"'{value.Replace("'", "'\\''", StringComparison.Ordinal)}'";
}
