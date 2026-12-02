using Examples.Domain;
using Examples.Kernel;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Examples.Adapters;

/// <summary>A team and its members in the store: the owner's schema, and the context's mapping of them.</summary>
internal static class TeamModel
{
    public const string TeamsTable = "teams";

    public const string MembersTable = "team_members";

    // begin-snippet: team-schema
    public static string TeamsSql { get; } = $"""
        create table {TeamsTable} (id uuid primary key, tenant text not null, name text not null);
        {LeveeSchema.Isolation(TeamsTable, "tenant")}
        create table {MembersTable} (id uuid primary key, team_id uuid not null references {TeamsTable} (id) on delete cascade, tenant text not null,
          email text not null, lead boolean not null default false, rank text not null, unique (team_id, email));
        {LeveeSchema.Isolation(MembersTable, "tenant")}
        {LeveeSchema.ChildOf(MembersTable, "team_id", TeamsTable, "id", "tenant")}
        """;
    // end-snippet

    public static void MapTeams(this ModelBuilder modelBuilder)
    {
        // begin-snippet: team-mapping
        modelBuilder.Entity<Team>(e =>
        {
            e.ToTable(TeamsTable);
            e.HasKey(t => t.Id);
            e.Property(t => t.Id).HasColumnName("id").HasConversion(id => id.Value, value => new TeamId(value));
            e.Property(t => t.Tenant).HasColumnName("tenant");
            e.Property(t => t.Name).HasColumnName("name");
            e.HasMany(t => t.Members).WithOne().HasForeignKey(m => m.TeamId).IsRequired();
        });
        modelBuilder.Entity<Member>(e =>
        {
            e.ToTable(MembersTable);
            e.HasKey(m => m.Id);
            e.Property(m => m.Id).HasColumnName("id");
            e.Property(m => m.TeamId).HasColumnName("team_id").HasConversion(id => id.Value, value => new TeamId(value));
            e.Property(m => m.Tenant).HasColumnName("tenant");
            e.Property(m => m.Email).HasColumnName("email");
            e.Property(m => m.Lead).HasColumnName("lead");
            e.ComplexProperty(m => m.Standing, s => s.Property(x => x.Rank).HasColumnName("rank"));
            e.HasIndex(m => new { m.TeamId, m.Email }).IsUnique();
        });
        // end-snippet
        modelBuilder.Entity<Bill>(e =>
        {
            e.ToTable("bills");
            e.HasKey(b => b.Id);
        });
    }
}
