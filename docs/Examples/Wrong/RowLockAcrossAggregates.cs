// fires: nothing
// role: Adapter
using Levee;
using Microsoft.EntityFrameworkCore;

namespace Examples.Wrong.RowLockAcrossAggregates;

/// <summary>A team's member as an aggregate of its own, the team named by its id.</summary>
public sealed class Seat
{
    public Guid Id { get; private set; }

    public Guid Team { get; private set; }

    public bool Lead { get; private set; }

    public void StepDown() => Lead = false;
}

public sealed class SeatsDb(DbContextOptions<SeatsDb> options) : DbContext(options)
{
    // The docs' Adapter project references a module (Onboarding), whose model its context maps.
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.MapModules();
}

internal sealed class EfSeats(SeatsDb db)
{
    // begin-snippet: rule-across-rows-wrong
    // Wrong: the rule lives between aggregates, held by a lock on a row neither operation changes
    public async Task<Result<Unit>> StepDownAsync(Guid team, Seat seat, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"select 1 from teams where id = {team} for update", ct);
        if (!await db.Set<Seat>().AnyAsync(s => s.Team == team && s.Id != seat.Id && s.Lead, ct))
        {
            return Error.Conflict("team.lead", "A team keeps a lead.");
        }
        seat.StepDown();
        return Unit.Value;
    }
    // end-snippet
}
