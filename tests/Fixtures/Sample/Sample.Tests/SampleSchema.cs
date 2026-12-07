using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Sample.Adapters;

namespace Sample.Tests;

/// <summary>What the Sample's owner runs: its tables, and its aggregates held, as a migration's <c>HoldAggregates</c> holds them.</summary>
internal static class SampleSchema
{
    public static string Sql { get; } = SampleDbContext.Sql + LeveeSchema.HoldAggregates(Model());

    private static Microsoft.EntityFrameworkCore.Metadata.IModel Model()
    {
        using var db = (SampleDbContext)Activator.CreateInstance(typeof(SampleDbContext), new DbContextOptionsBuilder<SampleDbContext>().UseNpgsql().Options)!;
        return db.Model;
    }
}
