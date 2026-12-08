namespace Levee;

/// <summary>
/// A user's consent at a vendor (OAuth 2.0's authorization code, and the refresh token it's exchanged for), kept by Levee for
/// the connection it's on: a value of the app's connection aggregate, made once as the connection is with <see cref="New"/>,
/// its column a UUID and its tokens sealed in Levee's own store, never on the row. An adapter consents to it, sends with it
/// and disconnects it in the operation that loaded the connection. A connection made again, or given another
/// <see cref="New"/>, starts with no consent.
/// </summary>
public sealed class OAuthGrant
{
    private OAuthGrant(Guid id, SealedSlot? slot, object? loadedBy, Type? root)
    {
        Id = id;
        Slot = slot;
        LoadedBy = loadedBy;
        Root = root;
    }

    /// <summary>This consent's own identity, made with it: what its tokens are kept under beside the row.</summary>
    internal Guid Id { get; }

    /// <summary>The row and column it was loaded from or saved to: none until then.</summary>
    internal SealedSlot? Slot { get; }

    /// <summary>The unit of work that loaded it: it's sent with only there.</summary>
    internal object? LoadedBy { get; }

    internal Type? Root { get; }

    /// <summary>A grant no one has consented to yet, for a connection being made.</summary>
    public static OAuthGrant New() => new(Guid.CreateVersion7(), null, null, null);

    /// <summary>As the store reads it: no row's until the entity it's on binds it.</summary>
    internal static OAuthGrant Read(Guid id) => new(id, null, null, null);

    internal OAuthGrant Bind(SealedSlot slot, object? loadedBy, Type root) => new(Id, slot, loadedBy, root);

    /// <summary>The grant as Levee's store keys it: the provider's, the row's, and this consent's own.</summary>
    internal OAuthGrantKey Key(string provider) => OAuthGrantKey.Of(provider,
        new OAuthConnectionRow(Slot!.Database, Slot.Schema, Slot.Table, Slot.Key, Id));

    public override string ToString() => Slot is { } slot ? $"[oauth grant {slot.Connection}]" : "[oauth grant]";
}
