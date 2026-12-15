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

/// <summary>
/// One holder's term on a connection's socket as its <see cref="InboundSocket"/> reaches it: the module's hold, which keeps each
/// envelope under the claim it took.
/// </summary>
internal interface IHeldSocket
{
    /// <summary>The source's name.</summary>
    string Source { get; }

    /// <summary>The root's key: the connection held.</summary>
    Guid Connection { get; }

    /// <summary>The cursor last committed under any claim on the connection, as this hold knows it: where a resume starts.</summary>
    string? Cursor { get; }

    /// <summary>Held across an envelope's accept and its acknowledgement: a second waits until the first is acknowledged.</summary>
    SemaphoreSlim Acknowledging { get; }

    /// <summary>Once spent, never held again.</summary>
    bool Spent { get; }

    void Spend();

    /// <summary>An envelope kept under the hold's claim, with the cursor a resume would start from after it.</summary>
    Task<SocketAnswer> AcceptAsync(string eventId, ReadOnlyMemory<byte> body, string? cursor, CancellationToken ct);
}

/// <summary>
/// What the inbound Host side checks of its routes once the Host has started, when every endpoint is mapped under its groups:
/// each webhook's mapping adds its check, and the module runs them as the Host starts. Each check once per key.
/// </summary>
internal sealed class WebhookRoutesAtStart
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<object, Func<string?>> _checks = new();

    public void Add(object key, Func<string?> check) => _checks.TryAdd(key, check);

    public IReadOnlyList<string> Problems() => [.. _checks.Values.Select(c => c()).OfType<string>().Distinct(StringComparer.Ordinal)];
}

/// <summary>A Host with a source needs the inbound module composed: nothing else keeps, polls or processes a delivery.</summary>
internal sealed class InboundComposedAtStart : ILeveeStartCheck
{
    public static readonly InboundComposedAtStart Instance = new();

    public static readonly StartupCheck Uncomposed = new("Inbound",
        "The inbound sources {0} are registered, and the app doesn't compose Levee's inbound module, so nothing would keep, poll or process their deliveries. "
        + "Fix: reference the Levee.Inbound package from the project that declares the app's context, <PackageReference Include=\"Levee.Inbound\" />, "
        + "and install it with LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs the grants.");

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var names = services.GetServices<InboundSource>().Select(s => s.Name).Order(StringComparer.Ordinal).ToList();
        return Task.FromResult<IReadOnlyList<string>>(names.Count > 0 && services.GetService<ComposedModules>()?.Provides<IInboundDeliveries>() != true
            ? [InboundComposedAtStart.Uncomposed.Format(string.Join(", ", names))]
            : []);
    }
}
