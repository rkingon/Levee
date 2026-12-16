namespace Levee.EntityFrameworkCore;

/// <summary>
/// Where sign-in's tables are (Levee.Identity's stores), and what each library's migrations are recorded in: named once, for
/// the stores, the owner's grants and dev's provisioning.
/// </summary>
internal static class IdentitySchema
{
    /// <summary>The schema both libraries' tables are in: granted to the identity role alone, never the app's.</summary>
    public const string Name = "identity";

    /// <summary>The login the stores connect as (<c>Postgres:Logins:identity</c>), and the key their data source is registered under.</summary>
    public const string Login = "identity";

    public const string UsersHistory = "levee_identity_users_migrations";

    public const string ServerHistory = "levee_identity_server_migrations";

    /// <summary>
    /// The store's answer to whether a client's id, or the subject its tokens would name it by, is already the identity provider's
    /// (<c>application</c>, <c>subject</c>, or null): the owner's adoption asks it, so core reads none of the store's tables.
    /// </summary>
    public const string ClientHeld = "levee_client_held";

    /// <summary>What the identity role may reach: the stores' tables, never their migrations' history.</summary>
    public static string Grants(string role, string schema = "public") =>
        LeveeSchema.StoreGrants(role, Name, [UsersHistory, ServerHistory], "the sign-in store", schema);
}
