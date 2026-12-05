// fires: LEVEE126
// role: Host
using Levee;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Wrong.Levee126;

public sealed record VendorHook(string Id);

public sealed class HooksInbound : IInboundSource<VendorHook>
{
    public string? EventId(InboundEnvelope envelope) => InboundSignatures.StandardWebhooksId(envelope);

    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => InboundSignatures.StandardWebhooks(envelope, material, now);

    public Task<Result<Unit>> DeliverAsync(VendorHook record, InboundDelivery delivery, InboundSender send, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

// The app's own table of each organization's hooks: the secret protected by hand, the organization beside it.
public interface IHookLines
{
    ValueTask<(string Organization, string Protected)?> FindAsync(string connection, CancellationToken ct);
}

public sealed record HookLine(string Subject, string Organization) : Principal(Subject), IParentScopedPrincipal
{
    string IParentScopedPrincipal.ParentKey => Organization;
}

public static class HooksInbox
{
    // begin-snippet: levee126-wrong
    // The webhook key, kept protected in a column of the app's own and opened here by hand: a second way to it, beside the seal.
    public static IServiceCollection AddHooksInbox(this IServiceCollection services) =>
        services.AddLeveeInbound<HooksInbound, VendorHook>("hooks", o => o.Connect = async (services, connection, ct) =>
            await services.GetRequiredService<IHookLines>().FindAsync(connection, ct) is ({ } organization, { } protectedKey)
                ? new InboundConnection(new HookLine($"hook/{connection}", organization), InboundBinding.UnderParent($"{connection}@{organization}", organization),
                    new InboundMaterial(Convert.FromBase64String(services.GetRequiredService<IDataProtectionProvider>().CreateProtector("hooks").Unprotect(protectedKey))))
                : null);
    // end-snippet
}
