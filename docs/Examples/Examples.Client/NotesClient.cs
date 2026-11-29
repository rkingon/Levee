using Examples.Contracts;
using Levee;
using Levee.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Client;

public static class NotesClientSetup
{
    // begin-snippet: client-setup
    // Typed by the Contracts project's own catalog; the authentication is the app's, a handler on the HttpClient.
    public static IServiceCollection AddNotesClient(this IServiceCollection services, Uri platform)
    {
        services.AddLeveeClient(Examples.Contracts.LeveeCatalog.Catalog, http => http.BaseAddress = platform)
            .AddHttpMessageHandler<NotesAuth>();
        return services.AddTransient<NotesAuth>();
    }
    // end-snippet
}

public sealed class NotesWriter(LeveeClient notes)
{
    // begin-snippet: client-send
    // The platform's own answer or its Error; a write retried under one idempotency key, so it's written once.
    public Task<Result<NoteView>> WriteAsync(string tenant, string text, CancellationToken ct) =>
        notes.SendAsync(new CreateNote(Guid.NewGuid(), tenant, text), ct);
    // end-snippet
}

internal sealed class NotesAuth : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Authorization = new("Bearer", Environment.GetEnvironmentVariable("NOTES_TOKEN"));
        return base.SendAsync(request, cancellationToken);
    }
}
