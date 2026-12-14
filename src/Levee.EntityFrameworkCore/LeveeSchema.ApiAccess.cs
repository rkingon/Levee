namespace Levee.EntityFrameworkCore;

/// <summary>
/// API access's part of the database (API keys, registered clients, the app's credential leads), the module <c>Levee.ApiAccess</c>
/// installs. Its SQL stays here, beside <see cref="LeveeSchema.CredentialLeads(Levee.CredentialLeads, string)"/>, which an app's
/// migration from before the module calls and which installs it where it isn't (G23). The same SQL core's upgrade ran until
/// 0.17.0, so its install takes over an earlier installation's tables, rows and all.
/// </summary>
internal sealed class ApiAccessSchema : ModuleSchema
{
    /// <summary>The module's name, as its package declares it.</summary>
    public const string Name = "api_access";

    /// <summary>The module's schema's version, as its package declares it: raised whenever its install makes something new.</summary>
    public const int Version = 1;

    public override string Install(string schema) => LeveeSchema.ApiAccess(schema);

    public override IReadOnlyList<ModuleFunction> Functions(string schema) =>
    [
        .. LeveeSchema.ApiKeyFunctions(schema).Concat(LeveeSchema.ClientFunctions(schema)).Concat(LeveeSchema.CredentialLeadFunctions(schema))
            .Select(f => new ModuleFunction(ModuleRole.Runtime, f)),
    ];

    /// <summary>The module as <see cref="LeveeSchema.ModuleInstall"/> installs it.</summary>
    public static LeveeSchema.InstalledModule Installed { get; } = new(Name, Version, new ApiAccessSchema());
}

public static partial class LeveeSchema
{
    /// <summary>API access's tables and functions: its keys, its leads, then its clients, as core's upgrade made them until 0.17.0.</summary>
    internal static string ApiAccess(string schema) => ApiKeys(schema) + "\n" + CredentialLeadsTable(schema) + "\n" + RegisteredClients(schema);
}
