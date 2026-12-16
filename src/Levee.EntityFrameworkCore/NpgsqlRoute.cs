using System.Runtime.CompilerServices;
using Npgsql;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// The routes a connection string may take as Npgsql reads it when it builds a data source: one for each host of its list,
/// each with its own port (<c>db:6432</c>) or the string's, and every alias of each key and what it falls back to where
/// one is unset.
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
        if (settings.Host is not { } hosts)
        {
            return [];
        }
        // Npgsql's own fallbacks: the user PGUSER names, else the process's; the database named for the user.
        var username = settings.Username ?? Environment.GetEnvironmentVariable("PGUSER") ?? Environment.UserName;
        var database = settings.Database ?? username;
        return [.. hosts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(each =>
        {
            var (host, port) = TrySplitHostPort(null, each, out var split, out var own) ? (split, own) : (each, settings.Port);
            return new DatabaseRoute(Socket(host) ? host : host.ToLowerInvariant(), port, database, username);
        })];
    }

    // A Unix socket's directory (or Linux's abstract namespace) is a path, whose case is the file system's; a host's is the DNS's to ignore.
    private static bool Socket(string host) => host.StartsWith('/') || host.StartsWith('@');

    // Npgsql splits a host's own port as it builds a data source, and says so nowhere public.
    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "TrySplitHostPort")]
    private static extern bool TrySplitHostPort(NpgsqlConnectionStringBuilder? builder, ReadOnlySpan<char> given, out string host, out int port);
}
