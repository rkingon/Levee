using Levee;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Examples.Composition;

// begin-snippet: credential-openings
// Every open of a tenant's credential, kept where the platform keeps its access log: the connection, what opened it and
// the caller's subject, each named, never the record or the principal whole, which may carry more than its subject.
internal sealed partial class CredentialOpeningsLog(ILogger<CredentialOpeningsLog> log) : ICredentialOpenings
{
    public Task OpenedAsync(CredentialOpening opening, CancellationToken ct)
    {
        Opened(log, opening.Connection, opening.Column, opening.Outcome, opening.Operation?.Name ?? opening.Source, opening.Caller?.Subject);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Connection} {Column}: {Outcome}, for {Use} as {Subject}")]
    private static partial void Opened(ILogger logger, string connection, string column, CredentialOpened outcome, string? use, string? subject);
}

public static class CredentialOpeningsComposition
{
    public static IServiceCollection AddCredentialOpeningsLog(this IServiceCollection services) =>
        services.AddScoped<ICredentialOpenings, CredentialOpeningsLog>();
}
// end-snippet
