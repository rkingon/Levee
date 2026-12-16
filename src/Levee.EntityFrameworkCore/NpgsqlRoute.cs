using Npgsql;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// The routes a connection string may take as Npgsql reads it when it builds a data source: one for each host of its list,
/// each with its own port (<c>db:6432</c>) or the string's, and every alias of each key and what it falls back to where
/// one is unset. None for one whose host names a port Npgsql refuses (not a number, or not above zero), which it builds
/// no data source for.
/// </summary>
internal static class NpgsqlRoute
{
    public static IReadOnlyList<DatabaseRoute> Of(string connectionString)
    {
        NpgsqlConnectionStringBuilder settings;
        try
        {
            settings = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException)
        {
            return [];
        }
        if (settings.Host is not { } hosts || string.IsNullOrWhiteSpace(hosts))
        {
            return [];
        }
        // Npgsql's own fallbacks: the user PGUSER names, else the process's; the database named for the user.
        var username = settings.Username ?? Environment.GetEnvironmentVariable("PGUSER") ?? Environment.UserName;
        var database = settings.Database ?? username;
        // One host is taken as written and never split where it's a socket's path; each of a list is trimmed and split, whatever it is.
        var listed = hosts.Contains(',', StringComparison.Ordinal);
        List<DatabaseRoute> routes = [];
        foreach (var each in listed ? hosts.Split(',', StringSplitOptions.TrimEntries) : [hosts])
        {
            var (host, port) = (each, settings.Port);
            if ((listed || !Socket(each)) && Split(each) is var (named, given))
            {
                if (given is not { } own || own <= 0)
                {
                    return [];
                }
                (host, port) = (named, own);
            }
            routes.Add(new DatabaseRoute(Socket(host) ? host : host.ToLowerInvariant(), port, database, username));
        }
        return routes;
    }

    /// <summary>
    /// A host's own port as Npgsql splits it off: at its last colon, where no colon comes before it, or where it follows an
    /// IPv6 address's closing bracket and the colon before it is inside (<c>[::1]:6432</c>, the brackets kept). Null where
    /// there's none to split; a port of null where there is one and it isn't a number.
    /// </summary>
    internal static (string Host, int? Port)? Split(string given)
    {
        var last = given.LastIndexOf(':');
        if (last == -1)
        {
            return null;
        }
        var before = given.AsSpan(0, last).LastIndexOf(':');
        var bracket = given.LastIndexOf(']');
        if (before != -1 && !(last > bracket && before < bracket))
        {
            return null;
        }
        return (given[..last], int.TryParse(given.AsSpan(last + 1), out var port) ? port : null);
    }

    // A Unix socket's directory (or Linux's abstract namespace) is a path, whose case is the file system's; a host's is the DNS's to ignore.
    private static bool Socket(string host) => Path.IsPathRooted(host) || host.StartsWith('@');
}
