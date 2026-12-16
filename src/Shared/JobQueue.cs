using Npgsql;

namespace Levee;

/// <summary>
/// Which queue a job's id is one of, as a Host's worker and dev's collector both name it: the server and database its rows
/// are in. Compiled into Levee.Oxbow, which names the queue its worker runs from, and the tool, which names the one it reads,
/// so the two names are made one way.
/// </summary>
internal static class JobQueue
{
    public static string Of(string connectionString)
    {
        var at = new NpgsqlConnectionStringBuilder(connectionString);
        return $"{at.Host}:{at.Port}/{at.Database}";
    }
}
