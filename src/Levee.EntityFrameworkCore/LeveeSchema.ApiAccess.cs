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

    /// <summary>
    /// The module's schema's version, as its package declares it: raised whenever its install makes something new. 3 names a
    /// credential's target from the platform, and keeps a receipt for one; 4 redeems one holding its lead before its lifetimes
    /// are judged.
    /// </summary>
    public const int Version = 4;

    /// <summary>What raises a request asked again for another credential, classified as <see cref="LeveeErrors.IdempotencyMismatch"/>.</summary>
    public const string ReceiptMismatchState = "LV010";

    public override string Install(string schema) => LeveeSchema.ApiAccess(schema);

    public override IReadOnlyList<ModuleFunction> Functions(string schema) =>
    [
        .. LeveeSchema.ApiKeyFunctions(schema).Concat(LeveeSchema.ClientFunctions(schema)).Concat(LeveeSchema.CredentialLeadFunctions(schema))
            .Concat(LeveeSchema.NamedCredentialFunctions(schema)).Select(f => new ModuleFunction(ModuleRole.Runtime, f)),
    ];

    public override IReadOnlyDictionary<string, Error> States { get; } = new Dictionary<string, Error>(StringComparer.Ordinal)
    {
        [ReceiptMismatchState] = Error.Conflict(LeveeErrors.IdempotencyMismatch, "The request was made before, for another credential: a new request has a new id."),
    };

    /// <summary>The module as <see cref="LeveeSchema.ModuleInstall"/> installs it.</summary>
    public static LeveeSchema.InstalledModule Installed { get; } = new(Name, Version, new ApiAccessSchema());
}

public static partial class LeveeSchema
{
    /// <summary>
    /// API access's tables and functions: its keys, its leads, then its clients, as core's upgrade made them until 0.17.0. The leads'
    /// table is locked first where it's there: a write issuing a key or a client holds its lead's row before it inserts, so DDL on
    /// their tables taken first would wait on that write while it waits on the DDL.
    /// </summary>
    internal static string ApiAccess(string schema) => $"""
        do $levee$
        begin
          if to_regclass('{schema}.{CredentialLeadTable}') is not null then
            lock table {schema}.{CredentialLeadTable} in exclusive mode;
          end if;
        end $levee$;
        {ApiKeys(schema)}
        {CredentialLeadsTable(schema)}
        {RegisteredClients(schema)}
        {NamedCredentials(schema)}
        """;
}
