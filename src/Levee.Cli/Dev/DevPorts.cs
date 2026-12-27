using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace Levee.Cli;

/// <summary>
/// The port each process <c>dotnet levee dev</c> runs listens on, where it listens, chosen in order: <c>--port Name=NNNN</c>; the URLs its
/// launchSettings.json's <c>applicationUrl</c> names, https as given (a port 0, as the scaffold writes it, names none); the one it had last time,
/// remembered in the app's <c>.levee/dev-ports.json</c>, while it's free; else a free one, then remembered. A port chosen
/// on purpose (the flag, its settings) that's taken refuses the run, never moves; a remembered one that's taken moves, and
/// says so.
/// </summary>
internal static class DevPorts
{
    internal enum Source
    {
        Flag,
        Settings,
        Remembered,
        Chosen,
    }

    /// <param name="Moved">The remembered port it couldn't have, when it moved.</param>
    internal sealed record Assigned(Dev.Runnable Runnable, int Port, Source Source, int? Moved = null)
    {
        public string Scheme { get; init; } = Uri.UriSchemeHttp;

        /// <summary>What else its launch profile has it listen on (its https beside its http).</summary>
        public IReadOnlyList<Launched> Also { get; init; } = [];

        /// <summary>The host it's reached at: localhost, or a web's own name under it (<c>dotnet levee dev --named-origins</c>).</summary>
        public string Host { get; init; } = Launched.Localhost;

        /// <summary>Where it's reached: what a web is given as its Host's URL.</summary>
        public string Url => new Launched(Scheme, Port, Host).Url;

        public IReadOnlyList<string> Urls => [Url, .. Also.Select(a => a.Url)];

        /// <summary>What its watch listens on: localhost always, since Kestrel binds every interface for a host name it doesn't know.</summary>
        public IReadOnlyList<string> Binds => [new Launched(Scheme, Port).Url, .. Also.Select(a => new Launched(a.Scheme, a.Port).Url)];

        /// <summary>
        /// Reached at <paramref name="host"/> over http alone: the development certificate an https URL is served with names
        /// localhost, and no other host.
        /// </summary>
        public Assigned At(string host) => this with
        {
            Host = Scheme == Uri.UriSchemeHttp ? host : Launched.Localhost,
            Also = [.. Also.Select(a => a with { Host = a.Scheme == Uri.UriSchemeHttp ? host : Launched.Localhost })],
        };

        /// <summary>The URLs dev chose a port for where the launch profile pinned others (a port 0 beside them).</summary>
        public IReadOnlyList<Launched> Picked { get; init; } = [];
    }

    /// <summary>A URL a launch profile names, on localhost, as dev listens; or one dev gave, at the host it gave it.</summary>
    internal sealed record Launched(string Scheme, int Port, string Host = Launched.Localhost)
    {
        public const string Localhost = "localhost";

        public string Url => $"{Scheme}://{Host}:{Port.ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>Where a port is looked for first: past what macOS holds (AirPlay's 5000 and 7000), beside the webs' Vite.</summary>
    internal const int First = 5100;

    private const int Last = 5999;

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>Where the ports are remembered: the app's own, self-ignoring, so it's never committed.</summary>
    internal static string File(string root) => Path.Combine(root, ".levee", "dev-ports.json");

    /// <summary>
    /// The <c>--port Name=NNNN</c> values, by the project they name (its short name or its whole): http unless the port says
    /// <c>https:</c>, a project given one of each at most, its http first.
    /// </summary>
    internal static IReadOnlyDictionary<string, IReadOnlyList<Launched>> Flags(IReadOnlyList<string> values, IReadOnlyList<Dev.Runnable> all)
    {
        var flags = new Dictionary<string, List<Launched>>(StringComparer.Ordinal);
        foreach (var value in values)
        {
            var parts = value.Split('=', 2, StringSplitOptions.TrimEntries);
            var (scheme, number) = parts.Length != 2 ? ("", "")
                : parts[1].StartsWith("https:", StringComparison.OrdinalIgnoreCase) ? (Uri.UriSchemeHttps, parts[1]["https:".Length..])
                : parts[1].StartsWith("http:", StringComparison.OrdinalIgnoreCase) ? (Uri.UriSchemeHttp, parts[1]["http:".Length..])
                : (Uri.UriSchemeHttp, parts[1]);
            if (parts.Length != 2 || !int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
            {
                throw new CliException($"--port {value} isn't a project and a port. Fix: --port Site=5101, a project's name and the port it listens on; https:5443 for https.");
            }
            var runnable = all.FirstOrDefault(r => string.Equals(r.Name, parts[0], StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Path.GetFileNameWithoutExtension(r.Project), parts[0], StringComparison.OrdinalIgnoreCase))
                ?? throw new CliException($"--port {value} names {parts[0]}, which isn't one of the app's Hosts or webs ({string.Join(", ", all.Select(r => r.Name))}). Fix: name one of them.");
            if (!runnable.Listens)
            {
                throw new CliException($"--port {value} names {runnable.Name}, a Host that doesn't listen (it isn't on Microsoft.NET.Sdk.Web, or its LeveeDevListens is false), "
                    + $"so dev gives it no port. Fix: drop --port {value}.");
            }
            var given = flags.TryGetValue(runnable.Project, out var had) ? had : flags[runnable.Project] = [];
            if (given.Any(l => l.Scheme == scheme))
            {
                throw new CliException($"--port gives {runnable.Name} two {scheme} ports. Fix: one of each at most, --port {runnable.Name}=NNNN --port {runnable.Name}=https:NNNN.");
            }
            given.Add(new Launched(scheme, port));
        }
        return flags.ToDictionary(f => f.Key, f => (IReadOnlyList<Launched>)[.. f.Value.OrderBy(l => l.Scheme == Uri.UriSchemeHttp ? 0 : 1)], StringComparer.Ordinal);
    }

    /// <summary>
    /// The URLs a project's launchSettings.json names for the profile <c>dotnet watch</c> runs (its <c>Project</c> one), http and
    /// https, its http one first, where a web is sent; null for none, or where every port is 0. A port 0 beside a pinned one is
    /// dev's to choose.
    /// </summary>
    internal static IReadOnlyList<Launched>? Settings(string project)
    {
        var settings = Path.Combine(Path.GetDirectoryName(project)!, "Properties", "launchSettings.json");
        if (!System.IO.File.Exists(settings))
        {
            return null;
        }
        try
        {
            using var json = JsonDocument.Parse(System.IO.File.ReadAllText(settings), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (!json.RootElement.TryGetProperty("profiles", out var profiles))
            {
                return null;
            }
            if (profiles.ValueKind == JsonValueKind.Object
                && profiles.EnumerateObject().FirstOrDefault(p => p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("commandName", out var c) && c.GetString() == "Project")
                    is { Value.ValueKind: JsonValueKind.Object } profile
                && profile.Value.TryGetProperty("applicationUrl", out var url) && url.ValueKind == JsonValueKind.String)
            {
                List<Launched> launched = [.. url.GetString()!.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(u => Uri.TryCreate(u, UriKind.Absolute, out var parsed) && parsed.Scheme is "http" or "https" ? new Launched(parsed.Scheme, parsed.Port) : null)
                    .OfType<Launched>().Distinct().OrderBy(l => l.Scheme == Uri.UriSchemeHttp ? 0 : 1)];
                return launched.All(l => l.Port == 0) ? null : launched;
            }
        }
        catch (JsonException)
        {
        }
        return null;
    }

    internal static Dictionary<string, int> Remembered(string root)
    {
        var file = File(root);
        if (!System.IO.File.Exists(file))
        {
            return new(StringComparer.Ordinal);
        }
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, int>>(System.IO.File.ReadAllText(file)) is { } read
                ? new(read, StringComparer.Ordinal) : new(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new(StringComparer.Ordinal);
        }
    }

    /// <summary>
    /// Keeps each assigned port by its project's name, and every URL it was given beside it (<see cref="RememberedUrls"/>),
    /// beside what's remembered of projects not run this time. A Host of <paramref name="chosen"/> that doesn't listen gives up
    /// what it was remembered by, which no project would take otherwise, and a port given to one is no longer another's, so
    /// both files name who has each.
    /// </summary>
    internal static void Remember(string root, IReadOnlyList<Assigned> assigned, IReadOnlyList<Dev.Runnable>? chosen = null)
    {
        var ports = Remembered(root);
        var urls = RememberedUrls(root);
        foreach (var quiet in chosen?.Where(r => !r.Listens) ?? [])
        {
            ports.Remove(Path.GetFileNameWithoutExtension(quiet.Project));
            urls.Remove(Path.GetFileNameWithoutExtension(quiet.Project));
        }
        foreach (var each in assigned)
        {
            var held = Reserved([each]);
            foreach (var stale in ports.Where(p => held.Contains(p.Value)).Select(p => p.Key).ToList())
            {
                ports.Remove(stale);
            }
            foreach (var (key, given) in urls.ToList())
            {
                urls[key] = [.. given.Where(l => !held.Contains(l.Port))];
            }
            ports[Path.GetFileNameWithoutExtension(each.Runnable.Project)] = each.Port;
            urls[Path.GetFileNameWithoutExtension(each.Runnable.Project)] = [new Launched(each.Scheme, each.Port, each.Host), .. each.Also];
        }
        Write(root, ports);
        System.IO.File.WriteAllText(UrlsFile(root), JsonSerializer.Serialize(
            new SortedDictionary<string, string[]>(urls.Where(u => u.Value.Count > 0).ToDictionary(u => u.Key, u => u.Value.Select(l => l.Url).ToArray()), StringComparer.Ordinal),
            Indented) + "\n");
    }

    /// <summary>
    /// Where the URLs dev last gave each project are kept, beside its ports: a port's scheme, and the ports beside it (its
    /// https), which <see cref="File"/>'s one port per project doesn't say.
    /// </summary>
    internal static string UrlsFile(string root) => Path.Combine(root, ".levee", "dev-urls.json");

    /// <summary>The URLs dev last gave each project, by its name; none for one it hasn't, or a file that doesn't read.</summary>
    internal static Dictionary<string, IReadOnlyList<Launched>> RememberedUrls(string root)
    {
        var file = UrlsFile(root);
        try
        {
            return System.IO.File.Exists(file) && JsonSerializer.Deserialize<Dictionary<string, string[]>>(System.IO.File.ReadAllText(file)) is { } read
                ? new(read.ToDictionary(r => r.Key, r => (IReadOnlyList<Launched>)[.. r.Value
                    .Select(u => Uri.TryCreate(u, UriKind.Absolute, out var parsed) ? new Launched(parsed.Scheme, parsed.Port, parsed.Host) : null).OfType<Launched>()]), StringComparer.Ordinal)
                : new(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new(StringComparer.Ordinal);
        }
    }

    /// <summary>Keeps a port of something else dev runs (the app's Postgres, by its container's name), which no project then takes.</summary>
    internal static void Remember(string root, string name, int port)
    {
        var ports = Remembered(root);
        ports[name] = port;
        Write(root, ports);
    }

    private static void Write(string root, Dictionary<string, int> ports)
    {
        var directory = Path.GetDirectoryName(File(root))!;
        Directory.CreateDirectory(directory);
        System.IO.File.WriteAllText(Path.Combine(directory, ".gitignore"), "# dotnet levee dev's own: never committed.\n*\n");
        System.IO.File.WriteAllText(File(root), JsonSerializer.Serialize(new SortedDictionary<string, int>(ports, StringComparer.Ordinal), Indented) + "\n");
    }

    /// <summary>
    /// Each listening process's port, Hosts first, in the order above; refuses a port chosen on purpose that's taken. A Host
    /// that doesn't listen has none, and none is remembered for it.
    /// </summary>
    internal static IReadOnlyList<Assigned> Assign(IReadOnlyList<Dev.Runnable> chosen, IReadOnlyDictionary<string, IReadOnlyList<Launched>> flags, Func<string, IReadOnlyList<Launched>?> settings,
        IReadOnlyDictionary<string, int> remembered, Func<int, bool> free, Func<int, string?> holder)
    {
        chosen = [.. chosen.Where(r => r.Listens)];
        var taken = new HashSet<int>();
        var assigned = new Dictionary<Dev.Runnable, Assigned>();
        List<(Dev.Runnable Runnable, IReadOnlyList<Launched> Launched, Source Source)> pinned = [];
        foreach (var runnable in chosen)
        {
            var launched = flags.TryGetValue(runnable.Project, out var flagged) ? flagged : settings(runnable.Project);
            if (launched is null || launched.All(l => l.Port == 0))
            {
                continue;
            }
            var source = flags.ContainsKey(runnable.Project) ? Source.Flag : Source.Settings;
            foreach (var at in launched.Where(l => l.Port != 0))
            {
                Hold(runnable, at.Port, at.Scheme, source);
            }
            pinned.Add((runnable, launched, source));
            assigned[runnable] = new Assigned(runnable, launched[0].Port, source) { Scheme = launched[0].Scheme, Also = [.. launched.Skip(1)] };
        }

        // A port named on purpose is the process's, or the run is refused: it never moves.
        void Hold(Dev.Runnable runnable, int port, string scheme, Source source)
        {
            if (taken.Contains(port) || !free(port))
            {
                var who = taken.Contains(port) ? $"by {assigned.Values.FirstOrDefault(a => a.Port == port || a.Also.Any(l => l.Port == port))?.Runnable.Name ?? runnable.Name}, which dev runs too"
                    : holder(port) is { } holds ? $"by {holds}" : "by another process";
                var https = scheme == Uri.UriSchemeHttps ? "https:" : "";
                var how = source == Source.Flag ? $"--port {runnable.Name}={https}{port}" : $"its launchSettings.json's applicationUrl";
                throw new CliException($"{runnable.Name} is to listen on port {port} ({how}), which is taken {who}. Fix: stop what holds it, "
                    + $"or give {runnable.Name} another: dotnet levee dev --port {runnable.Name}={https}NNNN, or http://127.0.0.1:0 in its launchSettings.json, which lets dev choose.");
            }
            taken.Add(port);
        }

        // What other projects remember stays theirs, so each keeps its port from one run to the next.
        var others = remembered.Where(r => !chosen.Any(c => Path.GetFileNameWithoutExtension(c.Project) == r.Key)).Select(r => r.Value).ToHashSet();
        int Next(int? moved = null)
        {
            var port = Enumerable.Range(First, Last - First + 1).FirstOrDefault(p => !taken.Contains(p) && !others.Contains(p) && p != moved && free(p));
            port = port == 0 ? Ephemeral() : port;
            taken.Add(port);
            return port;
        }

        // A port 0 beside pinned ones is dev's to choose, as a port none pins is.
        foreach (var (runnable, launched, source) in pinned.Where(p => p.Launched.Any(l => l.Port == 0)))
        {
            List<Launched> ports = [.. launched.Select(l => l.Port == 0 ? l with { Port = Next() } : l)];
            assigned[runnable] = new Assigned(runnable, ports[0].Port, source)
            {
                Scheme = ports[0].Scheme, Also = [.. ports.Skip(1)], Picked = [.. ports.Where(l => !launched.Contains(l))],
            };
        }
        foreach (var runnable in chosen.Where(r => !assigned.ContainsKey(r)))
        {
            int? moved = null;
            if (remembered.TryGetValue(Path.GetFileNameWithoutExtension(runnable.Project), out var last))
            {
                if (!taken.Contains(last) && free(last))
                {
                    taken.Add(last);
                    assigned[runnable] = new Assigned(runnable, last, Source.Remembered);
                    continue;
                }
                moved = last;
            }
            assigned[runnable] = new Assigned(runnable, Next(moved), Source.Chosen, moved);
        }
        return [.. chosen.Select(r => assigned[r])];
    }

    /// <summary>Every port the processes will listen on, which the app's Postgres mustn't take.</summary>
    internal static IReadOnlyList<int> Reserved(IReadOnlyList<Assigned> assigned) => [.. assigned.SelectMany(a => a.Also.Select(l => l.Port).Prepend(a.Port))];

    /// <summary>Each port dev chose, said as it's chosen: where the process will be, and how to pin another.</summary>
    internal static IEnumerable<string> Chose(IReadOnlyList<Assigned> assigned) => assigned
        .Where(a => a.Source == Source.Chosen || a.Picked.Count > 0)
        .Select(a => a.Source == Source.Chosen
            ? $"{a.Runnable.Name}: dev chose {a.Url}, free now, and keeps it for next time (.levee/dev-ports.json). "
                + "Its launchSettings.json's applicationUrl pins one instead, https as given (https://localhost:<your-port>)."
            : $"{a.Runnable.Name}: dev chose {string.Join(", ", a.Picked.Select(l => l.Url))}, free now, for its launchSettings.json's port 0; pin it there to keep it.");

    /// <summary>
    /// Whether nothing listens on <paramref name="port"/>: bound on every address, since a process listening on all of them
    /// (macOS's AirPlay, *:5000) still lets 127.0.0.1 alone be bound, and answers localhost all the same.
    /// </summary>
    internal static bool Free(int port)
    {
        IPAddress[] addresses = Socket.OSSupportsIPv6 ? [IPAddress.Loopback, IPAddress.Any, IPAddress.IPv6Loopback, IPAddress.IPv6Any] : [IPAddress.Loopback, IPAddress.Any];
        foreach (var address in addresses)
        {
            try
            {
                using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { ExclusiveAddressUse = true };
                if (address.AddressFamily == AddressFamily.InterNetworkV6)
                {
                    socket.DualMode = false;
                }
                socket.Bind(new IPEndPoint(address, port));
                socket.Listen();
            }
            catch (SocketException)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>What listens on <paramref name="port"/>, as lsof says it (ControlCenter, pid 619), where there's lsof; else null.</summary>
    internal static string? Holder(int port)
    {
        if (OperatingSystem.IsWindows())
        {
            return null;
        }
        try
        {
            using var lsof = Process.Start(Child.Unhanded(new ProcessStartInfo("lsof", ["-nP", $"-iTCP:{port.ToString(CultureInfo.InvariantCulture)}", "-sTCP:LISTEN", "-Fpc"])
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            }))!;
            var said = lsof.StandardOutput.ReadToEnd();
            if (!lsof.WaitForExit(TimeSpan.FromSeconds(5)))
            {
                lsof.Kill();
                return null;
            }
            var lines = said.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var pid = lines.FirstOrDefault(l => l.StartsWith('p'))?[1..];
            var command = lines.FirstOrDefault(l => l.StartsWith('c'))?[1..];
            return command is null ? null : pid is null ? command : $"{command} (pid {pid})";
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static int Ephemeral()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

}
