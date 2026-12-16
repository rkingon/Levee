using System.Diagnostics;

namespace Levee.Cli;

/// <summary>A process as it can't be mistaken for another: its id, and when it started, since an id is reused once it ends.</summary>
internal sealed record DevProcess(int Pid, DateTimeOffset StartedAt)
{
    public static DevProcess Current { get; } = Of(Environment.ProcessId) ?? new(Environment.ProcessId, DateTimeOffset.UtcNow);

    public static DevProcess? Of(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return new(pid, process.StartTime.ToUniversalTime());
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Whether this process still runs: one of its id that started at another time is another process.</summary>
    public bool Alive() => Of(Pid) is { } now && (now.StartedAt - StartedAt).Duration() < TimeSpan.FromSeconds(1);
}

/// <summary>A project a launcher runs under the collector, as the CLI, the UI and the collector's routes address it.</summary>
/// <param name="Development">dev runs it in Development, so a Host of them is handed the collector.</param>
/// <param name="Url">Where a browser reaches it (its advertised URL), for one that listens.</param>
/// <param name="Assembly">Its assembly's name as its build names it, a Host's: the name its model is asked for by.</param>
/// <param name="Client">A web's Identity:ClientId as dev composed its configuration when it started it (its environment, launch profile,
/// user secrets and settings files): the client a sign-in armed for it is held to; null where none is read.</param>
internal sealed record DevRunnable(string Name, string Project, bool Web, bool Listens, bool SignsIn, bool Development, string? Url, string? Assembly = null,
    string? Client = null);

/// <summary>One <c>dotnet levee dev</c> of the checkout and what it runs: the collector's own, or one that joined it.</summary>
/// <param name="JobsRole">
/// The jobs role this launch provisioned the checkout's database for, or null where it provisioned none with jobs: only the
/// role's name, never where the database is, which the collector reads from the checkout itself.
/// </param>
/// <param name="OwnCredentials">Its dev hands each Host its own credential (<see cref="DevCollector.HostCredential"/>), never the run's token: absent from an earlier tool's.</param>
internal sealed record DevLaunch(string Id, DevProcess Process, IReadOnlyList<DevRunnable> Runnables, string? JobsRole = null, bool OwnCredentials = false);

/// <summary>Every launch under this checkout's collector, the first its owner's; one whose process has ended is dropped.</summary>
internal sealed class DevRun(string root)
{
    private readonly List<DevLaunch> _launches = [];

    public string Root { get; } = root;

    public void Add(DevLaunch launch)
    {
        lock (_launches)
        {
            _launches.RemoveAll(l => l.Id == launch.Id);
            _launches.Add(launch);
        }
    }

    public bool Remove(string id)
    {
        lock (_launches)
        {
            return _launches.RemoveAll(l => l.Id == id) > 0;
        }
    }

    /// <summary>The jobs roles the live launches provisioned, distinct: one is the queue's, two disagree.</summary>
    public IReadOnlyList<string> JobsRoles() => [.. Launches().Select(l => l.JobsRole).OfType<string>().Distinct(StringComparer.Ordinal)];

    /// <summary>The launches whose processes still run: a launcher that died never says it left.</summary>
    public IReadOnlyList<DevLaunch> Launches()
    {
        lock (_launches)
        {
            _launches.RemoveAll(l => !l.Process.Alive());
            return [.. _launches];
        }
    }
}
