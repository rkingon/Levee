namespace Levee;

/// <summary>
/// The consent a poll of a root with an OAuth grant claimed its cursor under, held around the poll's read: a send under that
/// row's grant goes only under the consent each provider stood at as the cursor was claimed, so a cursor taken under one consent
/// never reaches the account another reached; and nothing the poll reads is answered from, or kept in, a read's cache.
/// </summary>
/// <param name="Row">The row as the grant store names it, <c>schema.table/key</c>.</param>
/// <param name="Grant">The grant on the row as it was claimed; null where it had none.</param>
/// <param name="Consents">Each provider's generation that stood on it then; a provider with none absent.</param>
internal sealed record PolledConsent(string Row, Guid? Grant, IReadOnlyDictionary<string, long> Consents)
{
    private static readonly AsyncLocal<PolledConsent?> Ambient = new();

    public static PolledConsent? Current => Ambient.Value;

    public static IDisposable Enter(PolledConsent consent)
    {
        var outer = Ambient.Value;
        Ambient.Value = consent;
        return new Left(outer);
    }

    /// <summary>
    /// The consent a send under <paramref name="key"/>'s grant is held to within the poll, given the one it names itself: its own
    /// for another row; one that never stands for another grant on the row, or a named one other than the claimed; otherwise the
    /// claimed one: 0 where none stood, so the send is answered as having no consent while none stands, and superseded once one does.
    /// </summary>
    internal ConsentGeneration? Fence(OAuthGrantKey key, ConsentGeneration? named)
    {
        if (key.Row.Connection != Row)
        {
            return named;
        }
        var never = new ConsentGeneration(key.Provider, key.Row.Key, Guid.Empty, 0);
        if (Grant != key.Row.Grant)
        {
            return never;
        }
        var stood = Consents.TryGetValue(key.Provider, out var generation) ? generation : 0;
        return named is { } own && own.Value != stood ? never : named ?? ConsentGeneration.Of(key, stood);
    }

    private sealed class Left(PolledConsent? outer) : IDisposable
    {
        public void Dispose() => Ambient.Value = outer;
    }
}
