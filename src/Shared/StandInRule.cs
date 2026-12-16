namespace Levee;

/// <summary>
/// What a provider is held to in Development, by one set of predicates compiled into the build's rule (LEVEE205) and into a
/// Development Host's registration and start, so what the build passes the start can't refuse. Each side states the facts
/// of the provider, from its symbols or its metadata, and this decides.
/// </summary>
internal static class StandInRule
{
    /// <summary><paramref name="dev"/>, a <c>Levee.Http.DevUses</c> value, is one of the six a provider declares, or 0 for none.</summary>
    public static bool Declarable(int dev) => dev is >= 0 and <= Drop;

    /// <summary>
    /// Whether a provider must have the stand-in its project declares: it ships, it's answered by one (it declares nothing, or
    /// <c>DevUses.StandIn</c>), and not every action is a declared delivery, which its capture answers.
    /// </summary>
    public static bool NeedsStandIn(bool ships, int dev, bool allDelivered) => ships && (dev is 0 or StandIn) && !allDelivered;

    // Levee.Http.DevUses, by value: 0 is undeclared.
    public const int StandIn = 1;
    public const int Real = 4;
    public const int Drop = 6;
}
