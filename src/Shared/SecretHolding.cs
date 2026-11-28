namespace Levee;

/// <summary>
/// Which members of a value its own converter writes whole count toward whether it carries a <c>[Secret]</c>, by one rule
/// compiled into the generator (a contract's <c>replayable</c>, LEVEE116) and the dispatcher (whether a key keeps an answer),
/// so what the catalog promises a keyed retry and what's kept can't drift apart. The wire's own redaction can't see what such
/// a converter writes, so every member the value holds where anything may read it counts. Each side walks the type and each of
/// its bases (<see cref="Walks"/>), every member declared there, private ones included, and hands this the same facts. The
/// dispatcher sees every member of a type from any assembly; the generator sees another assembly's only as its reference
/// shows them, so what that assembly hides is published by its own generator (<c>LeveeHeldSecret</c>) and read as one more fact.
/// </summary>
internal static class SecretHolding
{
    /// <summary>
    /// Whether a member declared on the type or a base is held where anything may read it: an instance property, not an
    /// indexer, with a public getter or <c>[JsonInclude]</c>; an instance field, public or <c>[JsonInclude]</c>. A member
    /// the compiler declared (a property's backing field) is the property's, counted there.
    /// </summary>
    public static bool Holds(bool property, bool instance, bool declaredByCompiler, bool indexer, bool publicRead, bool included) =>
        instance && !declaredByCompiler && !(property && indexer) && (publicRead || included);

    /// <summary>Whether a type in the chain is walked at all: the BCL's own (<c>System.*</c>) declare no <c>[Secret]</c>.</summary>
    public static bool Walks(string? @namespace) =>
        !(@namespace == "System" || @namespace?.StartsWith("System.", System.StringComparison.Ordinal) == true);
}
