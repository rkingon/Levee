using System.Net;
using System.Web;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

/// <summary>A guest's move as the web's merge records and begins it, read back for what it came to.</summary>
public sealed partial class IdentityHostTests
{
    /// <summary>The OAuth error the client is sent back with, or null.</summary>
    private static string? ClientError(HttpResponseMessage back) =>
        back.StatusCode == HttpStatusCode.Redirect && back.Headers.Location!.ToString().StartsWith(Web, StringComparison.Ordinal)
            ? HttpUtility.ParseQueryString(back.Headers.Location.Query)["error"]
            : null;

    /// <summary>The states of <paramref name="guest"/>'s moves, oldest first.</summary>
    private static async Task<string[]> MovesAsync(WebApplication app, string guest)
    {
        using var scope = app.Services.CreateScope();
        await using var command = scope.ServiceProvider.GetRequiredKeyedService<Npgsql.NpgsqlDataSource>(Levee.EntityFrameworkCore.IdentitySchema.Login)
            .CreateCommand("select state from identity.levee_guest_moves where guest = $1 order by created_at, id");
        command.Parameters.Add(new() { Value = guest });
        var states = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            states.Add(reader.GetString(0));
        }
        return [.. states];
    }

    /// <summary>
    /// A move of <paramref name="guest"/> into <paramref name="member"/> recorded and begun as a web's merge begins it, its
    /// operation not yet sent: as a Host that stopped right after leaves it.
    /// </summary>
    private static async Task<GuestMove> BegunMoveAsync(WebApplication app, string guest, string member, string? session = null, string client = "web")
    {
        using var scope = app.Services.CreateScope();
        var (store, moves) = (scope.ServiceProvider.GetRequiredService<GuestMoveStore>(), scope.ServiceProvider.GetRequiredService<GuestMoves>());
        var id = GuestMoveStore.Keyed("test", Guid.NewGuid().ToString("N"));
        var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
        await store.RecordAsync(new GuestMove(id, guest, session ?? Guid.NewGuid().ToString("N"), member, client, null, GuestMove.Pending, now.AddHours(1)), Ct);
        var (begun, refused) = await store.BeginAsync(id, moves.Promoter!, Ct);
        Assert.Null(refused);
        return begun!;
    }
}
