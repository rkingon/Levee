using System.Net;
using System.Web;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

/// <summary>
/// A sign-in that carries a guest records its proof as the guest's move and goes on to its last step, where the move is made:
/// the authorization request it returns to, or, on the provider's own pages, Finish.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>
    /// The rest of a sign-in that carried a guest, followed as a browser follows it: through its move's last step (the
    /// authorization request naming its move, Finish and its cookie's step), to the first answer that isn't one of them.
    /// </summary>
    private static async Task<HttpResponseMessage> MovedAsync(HttpClient http, HttpResponseMessage signedIn)
    {
        var response = signedIn;
        for (var hops = 0; hops < 6 && response.StatusCode == HttpStatusCode.Redirect && Moving(At(response)); hops++)
        {
            var next = await http.GetAsync(At(response).PathAndQuery.TrimStart('/'), Ct);
            if (!ReferenceEquals(response, signedIn))
            {
                response.Dispose();
            }
            response = next;
        }
        return response;
    }

    private static bool Moving(Uri at) =>
        at.Host == "localhost" && (at.AbsolutePath.TrimEnd('/') == "/" + IdentityEndpoints.Authorize && HttpUtility.ParseQueryString(at.Query)[GuestMoveFlow.Parameter] is not null
            || at.AbsolutePath == SignInPages.Finish);

    /// <summary>The move a sign-in's answer names, carried to its last step.</summary>
    private static string? MoveOf(HttpResponseMessage signedIn) =>
        signedIn.StatusCode == HttpStatusCode.Redirect ? HttpUtility.ParseQueryString(At(signedIn).Query)[GuestMoveFlow.Parameter] : null;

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
    /// A move of <paramref name="guest"/> into <paramref name="member"/> recorded and begun as a sign-in's last step begins it,
    /// its operation not yet sent: as a Host that stopped right after leaves it.
    /// </summary>
    private static async Task<GuestMove> BegunMoveAsync(WebApplication app, string guest, string member, string? session = null)
    {
        using var scope = app.Services.CreateScope();
        var (store, moves) = (scope.ServiceProvider.GetRequiredService<GuestMoveStore>(), scope.ServiceProvider.GetRequiredService<GuestMoves>());
        var (id, secret) = GuestMoveStore.New();
        var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
        await store.RecordAsync(new GuestMove(id, guest, session ?? Guid.NewGuid().ToString("N"), member, null, Guid.NewGuid().ToString("N"), now, "pwd", null, "local:/",
            System.Security.Cryptography.SHA256.HashData(secret), null, null, null, GuestMove.Pending, now.AddHours(1)), Ct);
        var (begun, refused) = await store.BeginAsync(id, moves.Promoter!, Caller.Person, null, Ct);
        Assert.Null(refused);
        return begun!;
    }
}
