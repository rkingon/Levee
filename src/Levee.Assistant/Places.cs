namespace Levee.Assistant;

/// <summary>Which operations run at a place.</summary>
internal static class Places
{
    /// <summary>
    /// Whether <paramref name="d"/> is a tool at <paramref name="place"/>: at a project, what names a partition; at an
    /// organization, what names a parent; at none, everything else, whose input chooses no place of its own.
    /// </summary>
    public static bool AppliesAt(OperationDescriptor d, AssistantPlace place) =>
        place.Scope is not null ? ScopeInputs.NamesScope(d)
        : place.Parent is not null ? ScopeInputs.NamesParent(d)
        : !ScopeInputs.NamesScope(d) && !ScopeInputs.NamesParent(d);

    /// <summary>
    /// Where <paramref name="person"/> is listed for tools at <paramref name="place"/>: a member at it, by their roles there; a
    /// credential bound to a place at it, refused elsewhere; anyone else (staff, an app's own record) as they always are, the
    /// place bound by the assistant apart. As <c>GET /ops</c> decides it for the assistant's listing.
    /// </summary>
    public static ListingPlace? ListedAt(Principal person, AssistantPlace place) =>
        person is IMemberPrincipal or IScopedPrincipal or IParentScopedPrincipal ? place.Held : null;

    /// <summary>The value the place fills into the inputs that carry it, and its key.</summary>
    public static string? Key(AssistantPlace place) => place.Scope ?? place.Parent;

    /// <summary>Where <paramref name="operation"/> runs, as the place sees it: its input's scope, or its parent.</summary>
    public static string? Named(IOperation operation, AssistantPlace place) =>
        place.Scope is not null ? (operation as IScopedOperation)?.ScopeKey
        : place.Parent is not null ? (operation as IParentScopedOperation)?.ParentKey
        : null;
}
