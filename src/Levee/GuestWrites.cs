namespace Levee;

/// <summary>
/// Whether a guest may still write: its sign-in's provider's say (Levee.Identity's), asked once a guest's write holds its turn
/// against the guest's move, so a write the move began after is refused before it commits.
/// </summary>
internal interface IGuestWrites
{
    /// <summary>True while <paramref name="guest"/> is still a guest and no move of its work has begun.</summary>
    Task<bool> HoldsAsync(string guest, CancellationToken ct);
}
