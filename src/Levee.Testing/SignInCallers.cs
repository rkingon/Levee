namespace Levee.Testing;

/// <summary>
/// The callers Levee's identity provider sends the app's sign-in operations as, which in production it alone makes: for a test
/// that sends one through the dispatcher as the provider would, so the access policy's grant to it is what admits it.
/// </summary>
public static class SignInCallers
{
    /// <summary>A parent's client's admission (<c>AdmitsParentClients</c>), held to <paramref name="parent"/>.</summary>
    /// <param name="parent">The parent the client is registered at (an organization's id).</param>
    public static ParentClientAdmitter ParentClientAdmission(string parent) => new(parent);
}
