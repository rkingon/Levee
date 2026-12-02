namespace Levee.EntityFrameworkCore;

/// <summary>
/// A DbContext of a separate bounded context: a generic subdomain the app doesn't model (identity: OpenIddict's stores),
/// its tables apart from the app's, used by the library it serves and never by the app's own code (LEVEE018). Levee's
/// unit of work, guard and row-level security check are the app's context's alone; this one is outside every operation.
/// It names the library it serves, and maps that library's entities alone (or the app's subclasses of them): startup
/// refuses it if it maps anything else, or a table the app's context maps, since the app's own data is the app's context's.
/// </summary>
/// <param name="library">The library whose store it is, as its assemblies are named: <c>OpenIddict</c>.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
[Brief("A library that keeps tables of its own (OpenIddict, an identity store)",
    Shape = "A context of its own marked [SeparateContext(\"Library\")], registered with AddLeveeSeparateContext<T>: outside every operation, mapping that library's entities alone, so two libraries (OpenIddict's applications and tokens, ASP.NET Core Identity's users) are two contexts. The app's own code never holds one: what it needs of the store is a port, and signing people in is an identity provider's (Signing people in, in production).",
    Index = "`[SeparateContext(\"Library\")]`, registered with `AddLeveeSeparateContext<T>`",
    Doc = "docs/postgres.md#Outside an operation")]
public sealed class SeparateContextAttribute(string library) : Attribute
{
    public string Library { get; } = library;
}
