namespace Levee;

/// <summary>
/// Who Levee.Identity sends the app's operations as (a code's delivery, a guest's work kept, the app's sign-in decision): the
/// platform, named so the access policy grants it sign-in's operations alone.
/// </summary>
public static class IdentitySender
{
    /// <summary>The subject of the <see cref="SystemPrincipal"/> each of sign-in's sends is made as.</summary>
    public const string Subject = "levee.identity";
}
