using System.Text.Json;
using Levee.Client;

namespace Levee.Assistant;

/// <summary>How the tools reach the platform: in a Host its dispatcher, in a web its client on the person's session.</summary>
internal interface IAssistantWire
{
    OperationCatalog Catalog { get; }

    /// <summary>Which of <paramref name="candidates"/> the person is listed at <paramref name="place"/>, in their order.</summary>
    Task<Result<IReadOnlyList<OperationDescriptor>>> ListedAsync(AssistantPlace place, IReadOnlyList<OperationDescriptor> candidates, CancellationToken ct);

    /// <summary>The call, as the person.</summary>
    Task<Result<JsonElement>> SendAsync(OperationDescriptor descriptor, JsonElement input, CancellationToken ct);
}

internal sealed class DispatcherWire(Dispatcher dispatcher, Principal person) : IAssistantWire
{
    public OperationCatalog Catalog => dispatcher.Catalog;

    public async Task<Result<IReadOnlyList<OperationDescriptor>>> ListedAsync(AssistantPlace place, IReadOnlyList<OperationDescriptor> candidates, CancellationToken ct)
    {
        if (person is AnonymousPrincipal)
        {
            return Error.Unauthenticated("An assistant acts for a signed-in person: sign in first.");
        }
        // Staff in person are listed as they always are, the place bound apart; anyone else by their roles at it.
        var at = StaffCallers.Are(person) && person is not IStaffDelegatePrincipal ? null : place.Held;
        // The whole catalog, as GET /ops lists it, so its refusals and its admissions' answers are the same here.
        var listed = await dispatcher.ListedAsync(person, dispatcher.Catalog.All.Where(d => !d.Internal), ct, at);
        return listed.IsSuccess ? candidates.Where(listed.Value.Contains).ToList() : listed.Error;
    }

    public Task<Result<JsonElement>> SendAsync(OperationDescriptor descriptor, JsonElement input, CancellationToken ct) =>
        dispatcher.SendFromClientAsync(Entry.Assistant, descriptor.Name, input, person, ct);
}

internal sealed class ClientWire(LeveeClient client) : IAssistantWire
{
    public OperationCatalog Catalog => client.Catalog;

    public async Task<Result<IReadOnlyList<OperationDescriptor>>> ListedAsync(AssistantPlace place, IReadOnlyList<OperationDescriptor> candidates, CancellationToken ct)
    {
        var names = await client.ListedAsync(place.Held, ReportedOrigin.Assistant, ct);
        return names.IsSuccess ? candidates.Where(d => names.Value.Contains(d.Name)).ToList() : names.Error;
    }

    public Task<Result<JsonElement>> SendAsync(OperationDescriptor descriptor, JsonElement input, CancellationToken ct) =>
        client.SendWireAsync(descriptor, input, ReportedOrigin.Assistant, ct);
}
