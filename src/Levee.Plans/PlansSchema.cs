using Levee.EntityFrameworkCore;

namespace Levee.Plans;

/// <summary>
/// A partition's plan, its flags set by the platform, and its settings: each table read by the partition it names, in every
/// subscope, and written by a platform operation alone (<see cref="LeveeSchema.PartitionReadOnly"/>), so no tenant's write
/// changes what the platform decided for it, whatever code it runs.
/// </summary>
internal sealed class PlansSchema : ModuleSchema
{
    public const string Plan = "levee_tenant_plan";

    public const string Flag = "levee_tenant_flag";

    public const string Settings = "levee_tenant_settings";

    public static readonly string[] Tables = [Plan, Flag, Settings];

    public override string Install(string schema) => $"""
        create table if not exists {schema}.{Plan} (
          partition text primary key,
          plan text not null
        );
        create table if not exists {schema}.{Flag} (
          partition text not null,
          flag text not null,
          enabled boolean not null,
          primary key (partition, flag)
        );
        create table if not exists {schema}.{Settings} (
          partition text not null,
          name text not null,
          value jsonb not null,
          primary key (partition, name)
        );
        {string.Join("\n", Tables.Select(t => Isolated($"{schema}.{t}", LeveeSchema.PartitionReadOnly($"{schema}.{t}", "partition", schema))))}
        """;
}
