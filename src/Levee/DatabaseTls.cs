using System.Security.Authentication;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

/// <summary>
/// A connection to the database Levee is handed, held to verified TLS as a Host starts: the app's context, a separate
/// context, Oxbow's jobs role, a drain. Registered by the package that's handed it; the unit of work's package checks them all.
/// </summary>
/// <param name="Name">How the refusal names it.</param>
/// <param name="ConnectionString">Its connection string, as the process resolves it.</param>
internal sealed record HeldConnection(string Name, Func<IServiceProvider, string?> ConnectionString)
{
    public static IServiceCollection Add(IServiceCollection services, HeldConnection connection)
    {
        if (!services.Any(d => d.ImplementationInstance is HeldConnection held && held.Name == connection.Name))
        {
            services.AddSingleton(connection);
        }
        return services;
    }
}

internal static class DatabaseTlsChecks
{
    private const string Area = "Postgres TLS";

    public static readonly StartupCheck Untrusted = new(Area,
        "{0} couldn't verify the database server's certificate against {1}, so the Host doesn't start: {2} Fix: set "
        + "Postgres:RootCertificate (Postgres__RootCertificate) to the path of the CA that signed the server's certificate (RDS: the "
        + "global bundle, global-bundle.pem), or add that CA to the image's trust store.");

    /// <summary>The TLS handshake's own refusal, wherever Npgsql or EF wrapped it.</summary>
    public static AuthenticationException? Handshake(Exception? e) => e switch
    {
        null => null,
        AuthenticationException refused => refused,
        _ => Handshake(e.InnerException),
    };

    /// <summary>What the server's certificate was verified against, as a refusal says it.</summary>
    public static string Against(string? rootCertificate) =>
        string.IsNullOrWhiteSpace(rootCertificate) ? "the OS's trust store (no Root Certificate is named)" : $"the Root Certificate {rootCertificate}";
}
