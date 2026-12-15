using Npgsql;

namespace Levee.EntityFrameworkCore;

/// <summary>A connection string's route as Npgsql reads it: every alias of each key, and what it falls back to where one is unset.</summary>
internal static class NpgsqlRoute
{
    public static DatabaseRoute? Of(string connectionString)
    {
        NpgsqlConnectionStringBuilder settings;
        try
        {
            settings = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException)
        {
            return null;
        }
        // Npgsql's own fallbacks: the user PGUSER names, else the process's; the database named for the user.
        var username = settings.Username ?? Environment.GetEnvironmentVariable("PGUSER") ?? Environment.UserName;
        return settings.Host is not { } host ? null : new DatabaseRoute(host.ToLowerInvariant(), settings.Port, settings.Database ?? username, username);
    }
}
