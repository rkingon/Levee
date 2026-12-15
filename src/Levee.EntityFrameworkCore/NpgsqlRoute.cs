using System.Runtime.CompilerServices;
using Npgsql;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// A connection string's route as Npgsql reads it when it builds a data source: every alias of each key, a host's own port
/// (<c>db:6432</c>) split from it, and what it falls back to where one is unset.
/// </summary>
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
        if (settings.Host is not { } host)
        {
            return null;
        }
        var port = settings.Port;
        if (TrySplitHostPort(null, host, out var split, out var own))
        {
            (host, port) = (split, own);
        }
        // Npgsql's own fallbacks: the user PGUSER names, else the process's; the database named for the user.
        var username = settings.Username ?? Environment.GetEnvironmentVariable("PGUSER") ?? Environment.UserName;
        return new DatabaseRoute(Socket(host) ? host : host.ToLowerInvariant(), port, settings.Database ?? username, username);
    }

    // A Unix socket's directory (or Linux's abstract namespace) is a path, whose case is the file system's; a host's is the DNS's to ignore.
    private static bool Socket(string host) => host.StartsWith('/') || host.StartsWith('@');

    // Npgsql splits a host's own port as it builds a data source, and says so nowhere public.
    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "TrySplitHostPort")]
    private static extern bool TrySplitHostPort(NpgsqlConnectionStringBuilder? builder, ReadOnlySpan<char> given, out string host, out int port);
}
