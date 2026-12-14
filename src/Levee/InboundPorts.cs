using Microsoft.Extensions.DependencyInjection;

namespace Levee;

/// <summary>
/// The inbound module's acceptor, as its Host side's route reaches it: the Host side references Levee's core alone, never the
/// module, so a Host takes the module through the project that declares the app's context, as every root does.
/// </summary>
internal interface IWebhookAcceptor
{
    /// <summary>The source registered as <paramref name="source"/>; a throw where none is.</summary>
    InboundSource Find(Type source);

    Task<InboundAnswer> AcceptAsync(InboundSource source, string connection, InboundEnvelope envelope, CancellationToken ct, string? rootName = null);

    /// <summary>A replay under <c>dotnet levee dev</c> signed for the connection its route names, as the vendor would sign it.</summary>
    Task<DevSigned> DevSignAsync(InboundSource source, string connection, InboundEnvelope envelope, string? rootName, CancellationToken ct);
}

/// <summary>
/// A poll or a held socket run now, as its job would run it, for <c>Levee.Testing</c>'s faked vendors: Levee.Testing references no
/// module, so what it drives is resolved where the module is composed, and a test root that composes none drives nothing.
/// </summary>
internal interface IInboundDriver
{
    Task<PollEnd> PollAsync(InboundSource source, Guid connection, string? rootName, string? child, CancellationToken ct);

    Task<HoldEnd> HoldAsync(InboundSource source, Guid connection, CancellationToken ct);
}

/// <summary>Where a held socket's envelope is kept: the module's holder, under the claim <see cref="SocketHold"/> took.</summary>
internal interface ISocketInbox
{
    Task<SocketAnswer> AcceptAsync(SocketHold hold, string eventId, ReadOnlyMemory<byte> body, string? cursor, CancellationToken ct);
}

/// <summary>A Host with a source needs the inbound module composed: nothing else keeps, polls or processes a delivery.</summary>
internal sealed class InboundComposedAtStart : ILeveeStartCheck
{
    public static readonly InboundComposedAtStart Instance = new();

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var names = services.GetServices<InboundSource>().Select(s => s.Name).Order(StringComparer.Ordinal).ToList();
        return Task.FromResult<IReadOnlyList<string>>(names.Count > 0 && services.GetService<ComposedModules>()?.All.Any(m => m.Name == InboundModuleName) != true
            ? [InboundChecks.Uncomposed.Format(string.Join(", ", names))]
            : []);
    }

    /// <summary>The inbound module's name, as its package declares it.</summary>
    public const string InboundModuleName = "inbound";
}

/// <summary>
/// <see cref="IInboundDeliveries"/> where the app doesn't compose the inbound module: a handler taking it resolves, and its call
/// is refused with the reference that composes it.
/// </summary>
internal sealed class UncomposedInboundDeliveries : IInboundDeliveries
{
    public Task<IReadOnlyList<InboundDeliveryView>> ListAsync(string source, DateTimeOffset since, int take, CancellationToken ct) =>
        throw new InvalidOperationException(InboundChecks.DeliveriesUncomposed.Format("listed"));

    public Task<InboundReplay> ReplayAsync(Guid delivery, CancellationToken ct) =>
        throw new InvalidOperationException(InboundChecks.DeliveriesUncomposed.Format("replayed"));
}
