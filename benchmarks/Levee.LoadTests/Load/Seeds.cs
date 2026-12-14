using Levee.Generated;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Contracts;

namespace Levee.LoadTests;

internal static class Seeds
{
    /// <summary>
    /// <paramref name="perTenant"/> notes in each tenant, written by the owner past the pipeline (thousands at once): each
    /// tenant's ids, the exact set a read in its scope must return.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, IReadOnlySet<Guid>>> NotesAsync(LoadDatabase database, IReadOnlyList<string> tenants, int perTenant,
        CancellationToken ct)
    {
        await using var connection = await database.Owner.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand("""
            insert into notes (id, tenant, text, created_at)
              select gen_random_uuid(), t, 'seed ' || g, now() from unnest($1::text[]) t, generate_series(1, $2) g
            returning id, tenant
            """, connection) { CommandTimeout = 0 };
        command.Parameters.AddWithValue(tenants.ToArray());
        command.Parameters.AddWithValue(perTenant);
        var ids = tenants.ToDictionary(t => t, _ => new HashSet<Guid>(), StringComparer.Ordinal);
        await using (var read = await command.ExecuteReaderAsync(ct))
        {
            while (await read.ReadAsync(ct))
            {
                ids[read.GetString(1)].Add(read.GetGuid(0));
            }
        }
        await LoadDatabase.Execute(connection, "analyze notes", ct);
        return ids.ToDictionary(p => p.Key, p => (IReadOnlySet<Guid>)p.Value, StringComparer.Ordinal);
    }

    /// <summary>A team in each tenant with <paramref name="members"/> members, formed and joined through the pipeline as the app does.</summary>
    public static async Task<IReadOnlyDictionary<string, Guid>> TeamsAsync(IHost host, IReadOnlyList<string> tenants, int members, CancellationToken ct)
    {
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var teams = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var tenant in tenants)
        {
            var caller = LoadMember.Of(tenant);
            var team = Guid.CreateVersion7();
            Must(await dispatcher.SendAsync(new FormTeam(team, tenant, $"team of {tenant}"), caller, ct), "teams.form");
            for (var i = 0; i < members; i++)
            {
                Must(await dispatcher.SendAsync(new AddMember(team, tenant, Guid.CreateVersion7(), $"seed{i}@{tenant}.load"), caller, ct), "teams.add_member");
            }
            teams[tenant] = team;
        }
        return teams;
    }

    public static T Must<T>(Result<T> result, string what) => result.IsSuccess
        ? result.Value
        : throw new InvalidOperationException($"Seeding failed: {what} answered {result.Error!.Code}: {result.Error.Message}");
}
