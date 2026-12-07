using System.Text.Json;

namespace Levee.Cli.Tests;

/// <summary>A Docker that keeps its containers and volumes as the docker CLI answers for them, as far as dev reads them back.</summary>
internal sealed class FakeDocker : DevDatabase.IDocker
{
    internal sealed record Made(Dictionary<string, string> Labels, string? Volume, int Port, string Image)
    {
        public bool Running { get; set; }
    }

    public Dictionary<string, Made> Containers { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, Dictionary<string, string>> Volumes { get; } = new(StringComparer.Ordinal);

    public List<string> Ran { get; } = [];

    /// <summary>Ports another process holds: a run publishing one fails as docker's does, after making the container.</summary>
    public HashSet<int> Taken { get; } = [];

    /// <summary>An answer of its own for a command, by its first words (<c>start</c>, <c>container inspect</c>), over the kept state.</summary>
    public Dictionary<string, (int Code, string Said)> Answers { get; } = new(StringComparer.Ordinal);

    /// <summary>What another run does between dev's look and its <c>volume create</c>, by the volume's name.</summary>
    public Action<string>? Meanwhile { get; set; }

    public Task<(int Code, string Said)> RunAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        Ran.Add(string.Join(' ', args));
        if (Answers.TryGetValue(args[0], out var answer) || (args.Count > 1 && Answers.TryGetValue($"{args[0]} {args[1]}", out answer)))
        {
            return Task.FromResult(answer);
        }
        return Task.FromResult(args.ToArray() switch
        {
            ["info", ..] => (0, "29.1.3"),
            ["container", "inspect", var name] => Containers.TryGetValue(name, out var c) ? (0, Inspect(name, c))
                : (1, $"Error response from daemon: No such container: {name}"),
            ["volume", "inspect", var name] => Volumes.TryGetValue(name, out var labels) ? (0, JsonSerializer.Serialize(new[] { new { Name = name, Labels = labels } }))
                : (1, $"Error response from daemon: get {name}: no such volume"),
            ["volume", "create", .. var rest] => Volume(rest),
            ["run", .. var rest] => Run(rest),
            ["start", var name] => Taken.Contains(Containers[name].Port)
                ? (1, $"Error response from daemon: driver failed programming external connectivity: Bind for 127.0.0.1:{Containers[name].Port} failed: port is already allocated")
                : Set(name, running: true),
            ["stop", var name] => Set(name, running: false),
            ["rm", "--force", "--volumes", var name] => Containers.Remove(name) ? (0, name) : (0, ""),
            ["volume", "rm", var name] => Volumes.Remove(name) ? (0, name) : (1, $"Error response from daemon: get {name}: no such volume"),
            ["container", "ls", .. var rest] => (0, string.Join('\n', Containers.Where(c => Matches(c.Value.Labels, rest)).Select(c => c.Key))),
            ["volume", "ls", .. var rest] => (0, string.Join('\n', Volumes.Where(v => Matches(v.Value, rest)).Select(v => v.Key))),
            _ => throw new InvalidOperationException($"The fake has no answer for docker {string.Join(' ', args)}."),
        });
    }

    private (int, string) Set(string name, bool running)
    {
        Containers[name].Running = running;
        return (0, name);
    }

    private (int, string) Volume(string[] rest)
    {
        Meanwhile?.Invoke(rest[^1]);
        Volumes.TryAdd(rest[^1], Labels(rest));
        return (0, rest[^1]);
    }

    private (int, string) Run(string[] rest)
    {
        string After(string flag) => rest[Array.IndexOf(rest, flag) + 1];
        var name = After("--name");
        var port = int.Parse(After("--publish").Split(':')[1], System.Globalization.CultureInfo.InvariantCulture);
        var volume = After("--volume").Split(':')[0];
        Volumes.TryAdd(volume, new(StringComparer.Ordinal));
        Containers[name] = new Made(Labels(rest), volume, port, rest[^1]) { Running = !Taken.Contains(port) };
        return Taken.Contains(port)
            ? (125, $"docker: Error response from daemon: driver failed programming external connectivity on endpoint {name}: Bind for 127.0.0.1:{port} failed: port is already allocated.")
            : (0, "f00d");
    }

    private static Dictionary<string, string> Labels(string[] args) =>
        args.Select((a, i) => (a, i)).Where(p => p.a == "--label").Select(p => args[p.i + 1].Split('=', 2)).ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);

    private static bool Matches(Dictionary<string, string> labels, string[] args) =>
        args.Select((a, i) => (a, i)).Where(p => p.a == "--filter").Select(p => args[p.i + 1]["label=".Length..].Split('=', 2))
            .All(f => labels.GetValueOrDefault(f[0]) == f[1]);

    private static string Inspect(string name, Made c) => JsonSerializer.Serialize(new[]
    {
        new
        {
            Name = "/" + name,
            State = new { c.Running },
            HostConfig = new { PortBindings = new Dictionary<string, object[]> { ["5432/tcp"] = [new { HostIp = "127.0.0.1", HostPort = c.Port.ToString(System.Globalization.CultureInfo.InvariantCulture) }] } },
            Config = new { c.Image, c.Labels },
            Mounts = c.Volume is null ? [] : new[] { new { Type = "volume", Name = c.Volume, Destination = "/var/lib/postgresql/data" } },
        },
    });
}
