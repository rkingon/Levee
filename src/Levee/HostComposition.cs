namespace Levee;

/// <summary>
/// How a Host composes the Host side of a module of Levee's own, as every Fix and Shape writes it: the generated
/// <c>AddLeveeHost</c>, each side's choices in it, and <c>MapLeveeHost</c>. A side's own <c>Add…</c> or <c>Map…</c> beside them
/// fails the build (LEVEE196), so no message tells a Host to write one.
/// </summary>
internal static class HostComposition
{
    /// <summary>Sign-in composed, its choices left to the app.</summary>
    public const string SignIn = Head + "<YourSignIn>))";

    public const string Mapped = "app.MapLeveeHost()";

    /// <summary>The start of sign-in's composition, for a Shape a constant must hold; its choices on <c>o</c>, then <c>))</c>.</summary>
    public const string Head = "builder.AddLeveeHost(host => host.Identity(o => ";

    /// <summary>Sign-in composed with <paramref name="choices"/> on its options (<c>o</c>), and <paramref name="authentication"/> on its authentication (<c>auth</c>).</summary>
    public static string SignInWith(string choices, string? authentication = null) =>
        Head + choices + (authentication is null ? "" : ", auth => " + authentication) + "))";
}
