namespace Levee.Inbound;

/// <summary>Whether a test's faked vendors (Levee.Testing's) hold this Host's scheduled polls and socket supervisors to what it drives.</summary>
internal static class InboundFakes
{
    /// <summary>Polls are held while any wire is and every one holds them.</summary>
    public static bool HoldPolls(IEnumerable<InboundPollsHeld> wires) => wires.ToList() is { Count: > 0 } all && all.All(w => w.Held);

    /// <summary>Supervisors are held while any fake socket is, unless one runs them in the background.</summary>
    public static bool HoldSockets(IEnumerable<InboundSocketsHeld> fakes) => fakes.ToList() is { Count: > 0 } all && !all.Any(f => f.Background);
}
