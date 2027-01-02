using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

/// <summary>
/// A web's session refreshed once per refresh token, however often it's asked: the redemption and its answer commit in one
/// transaction, in the session's turn, and the same refresh token presented again for that session (another replica, a
/// request delayed past another's, an answer that never reached the web) is given the same answer, never a replay that
/// would end the session. A refresh token the session has moved two refreshes past is answered <c>levee_session_moved</c>,
/// before it's read, so a late request ends nothing. Only a confidential client naming its session
/// (<see cref="SessionParameter"/>, the key it keeps it under) is answered so; its tokens are sealed under the key ring.
/// </summary>
internal static class WebRefreshes
{
    public const string SessionParameter = "levee_session";

    public const string Moved = "levee_session_moved";

    private const string Turn = "levee.web_refresh";

    private const string Recorded = "levee.web_refresh_recorded";

    // Whose refresh it answered and the partition it's bound to, sealed with the answer and never answered again: a replay is
    // refused once either ends. One recorded before partitions could end names none.
    private const string SubjectKept = "levee_subject";

    private const string PartitionKept = "levee_partition";

    private static readonly string[] Kept = [Parameters.AccessToken, Parameters.RefreshToken, Parameters.IdToken, Parameters.TokenType, Parameters.Scope];

    private sealed record Session(IDbContextTransaction Transaction, string Client, string Key, byte[] Presented);

    /// <summary>Before the refresh token is read: the session's turn taken, and a refresh already answered answered again.</summary>
    internal sealed class Answered : IOpenIddictServerHandler<OpenIddictServerEvents.ProcessAuthenticationContext>
    {
        public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor
            .CreateBuilder<OpenIddictServerEvents.ProcessAuthenticationContext>()
            .UseScopedHandler<Answered>()
            .SetOrder(OpenIddictServerHandlers.ValidateRefreshToken.Descriptor.Order - 1)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

        public async ValueTask HandleAsync(OpenIddictServerEvents.ProcessAuthenticationContext context)
        {
            if (context.IsRejected || context.EndpointType != OpenIddictServerEndpointType.Token || context.Request?.IsRefreshTokenGrantType() != true
                || context.Request.GetParameter(SessionParameter)?.ToString() is not { Length: 43 } key || context.ClientId is not { Length: > 0 } client
                || context.Request.RefreshToken is not { Length: > 0 } refresh
                || context.Transaction.GetHttpRequest()?.HttpContext.RequestServices is not { } services)
            {
                return;
            }
            var ct = context.CancellationToken;
            // A confidential web's alone: a public client's refresh token answered again would outlive its reuse window for anyone holding it.
            var applications = services.GetRequiredService<IOpenIddictApplicationManager>();
            if (await applications.FindByClientIdAsync(client, ct) is not { } application || !await applications.HasClientTypeAsync(application, ClientTypes.Confidential, ct))
            {
                return;
            }
            var db = services.GetRequiredService<LeveeIdentityServerDb>();
            var presented = SHA256.HashData(Encoding.UTF8.GetBytes(refresh));
            // Its checks take other connections while the turn holds this one: admitted before it's taken.
            var held = new Held(await services.GetRequiredService<HeldConnections>().AdmitAsync(ct));
            try
            {
                var transaction = held.Transaction = await db.Database.BeginTransactionAsync(ct);
                await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended({client + "\n" + key}, 4))", ct);
                var connection = (NpgsqlConnection)db.Database.GetDbConnection();
                await using var read = new NpgsqlCommand("""
                    select response, issued_at, expires_at from identity.levee_web_refreshes where client_id = $1 and presented = $2 and key = $3
                    """, connection, (NpgsqlTransaction)transaction.GetDbTransaction());
                read.Parameters.Add(new() { Value = client });
                read.Parameters.Add(new() { Value = presented });
                read.Parameters.Add(new() { Value = key });
                (bool Found, byte[]? Answered, DateTimeOffset Issued, DateTimeOffset? Expires) recorded = default;
                // Read and disposed once, before the turn lets its connection go: Npgsql hands a pooled connection's reader to the
                // next command that takes it, so a reader disposed again after that would consume another request's.
                await using (var reader = await read.ExecuteReaderAsync(ct))
                {
                    if (await reader.ReadAsync(ct))
                    {
                        recorded = (true, reader.IsDBNull(0) ? null : reader.GetFieldValue<byte[]>(0), reader.GetFieldValue<DateTimeOffset>(1),
                            reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2));
                    }
                }
                if (recorded.Found)
                {
                    await held.DisposeAsync();
                    if (recorded.Answered is null)
                    {
                        context.Reject(Moved, "The session has refreshed past this refresh token; read it again.");
                        return;
                    }
                    var answer = Open(services, recorded.Answered);
                    var identity = answer.TryGetValue("id_token", out var id) && new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler().CanReadToken(id)
                        ? new Microsoft.IdentityModel.JsonWebTokens.JsonWebToken(id)
                        : null;
                    // Never answered again past its sign-in's end (a web's sign-out), which every token it holds is refused for.
                    if (identity?.Claims.FirstOrDefault(c => c.Type == LeveeClaims.SessionId)?.Value is { Length: > 0 } sid
                        && await services.GetRequiredService<SessionEnds>().EndedAsync(sid, ct))
                    {
                        context.Reject(Errors.InvalidGrant, "The sign-in this token carries has ended.");
                        return;
                    }
                    // Nor once its account has ended; one recorded without whose it is (an earlier release's, with no identity token) is
                    // never answered again blind: the web reads its session again.
                    var subject = answer.Remove(SubjectKept, out var kept) ? kept : identity?.Subject;
                    if (subject is not { Length: > 0 })
                    {
                        context.Reject(Moved, "The session has refreshed past this refresh token; read it again.");
                        return;
                    }
                    if (await services.GetRequiredService<AccountEndings>().EndedAsync(subject, ct))
                    {
                        context.Reject(Errors.InvalidGrant, "The account this token was issued to has ended.");
                        return;
                    }
                    if (answer.Remove(PartitionKept, out var partition)
                        && await services.GetRequiredService<TokenHolds>().PartitionRefusedAsync(new HeldToken(subject, false, null, null, false, null, false, null, null, null)
                            { Partition = partition }, ct) is { } partitionEnded)
                    {
                        context.Reject(partitionEnded == TokenHolds.PartitionUnread ? Errors.TemporarilyUnavailable : Errors.InvalidGrant, partitionEnded);
                        return;
                    }
                    context.Transaction.SetProperty(Recorded, new RecordedAnswer(answer, recorded.Issued, recorded.Expires));
                    context.Reject(Errors.InvalidGrant, "Answered as before.");
                    return;
                }
                context.Transaction.SetProperty(Turn, new Session(transaction, client, key, presented));
                context.Transaction.GetHttpRequest()!.HttpContext.Response.RegisterForDisposeAsync(held);
            }
            catch
            {
                await held.DisposeAsync();
                throw;
            }
        }
    }

    /// <summary>The turn's transaction and its admission, let go together, once: the admission whatever the transaction's end.</summary>
    private sealed class Held(IAsyncDisposable admitted) : IAsyncDisposable
    {
        private int _disposed;

        public IDbContextTransaction? Transaction { get; set; }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
            {
                return;
            }
            try
            {
                if (Transaction is not null)
                {
                    await Transaction.DisposeAsync();
                }
            }
            finally
            {
                await admitted.DisposeAsync();
            }
        }
    }

    private sealed record RecordedAnswer(Dictionary<string, string> Parameters, DateTimeOffset Issued, DateTimeOffset? Expires);

    /// <summary>
    /// As the answer is applied, before it's written: a refresh answered is recorded with it, and the turn committed, whatever
    /// the answer (a refusal's own revocation stands); one answered before is answered again, its lifetime what's left of it.
    /// </summary>
    internal sealed class Record : IOpenIddictServerHandler<OpenIddictServerEvents.ApplyTokenResponseContext>
    {
        public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor
            .CreateBuilder<OpenIddictServerEvents.ApplyTokenResponseContext>()
            .UseScopedHandler<Record>()
            .SetOrder(int.MinValue + 100_000)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

        public async ValueTask HandleAsync(OpenIddictServerEvents.ApplyTokenResponseContext context)
        {
            var services = context.Transaction.GetHttpRequest()?.HttpContext.RequestServices;
            var now = services?.GetRequiredService<TimeProvider>().GetUtcNow() ?? DateTimeOffset.UtcNow;
            if (context.Transaction.GetProperty<RecordedAnswer>(Recorded) is { } recorded)
            {
                var again = new OpenIddictResponse();
                foreach (var (name, value) in recorded.Parameters)
                {
                    again.SetParameter(name, value);
                }
                if (recorded.Expires is { } expires)
                {
                    again.ExpiresIn = (long)Math.Max(0, Math.Floor((expires - now).TotalSeconds));
                }
                context.Response = again;
                return;
            }
            if (context.Transaction.GetProperty<Session>(Turn) is not { } session || services is null)
            {
                return;
            }
            var response = context.Response;
            if (response.Error is null && response.AccessToken is { Length: > 0 })
            {
                var parameters = Kept.Where(p => response.GetParameter(p)?.ToString() is { Length: > 0 })
                    .ToDictionary(p => p, p => response.GetParameter(p)!.ToString()!, StringComparer.Ordinal);
                var issued = IssuedGrant.Of(context.Transaction.GetHttpRequest()!.HttpContext);
                if (issued?.GetClaim(Claims.Subject) is { Length: > 0 } subject)
                {
                    parameters[SubjectKept] = subject;
                }
                if (issued is not null && HeldToken.Of(issued).Partition is { } partition)
                {
                    parameters[PartitionKept] = partition;
                }
                var connection = (NpgsqlConnection)services.GetRequiredService<LeveeIdentityServerDb>().Database.GetDbConnection();
                var transaction = (NpgsqlTransaction)session.Transaction.GetDbTransaction();
                // The two refreshes before this one stay answerable; anything older is only known, so a late one is moved, never a replay.
                await using (var forget = new NpgsqlCommand("""
                    update identity.levee_web_refreshes set response = null
                    where client_id = $1 and key = $2 and response is not null
                      and created_at < (select max(created_at) from identity.levee_web_refreshes where client_id = $1 and key = $2)
                    """, connection, transaction))
                {
                    forget.Parameters.Add(new() { Value = session.Client });
                    forget.Parameters.Add(new() { Value = session.Key });
                    await forget.ExecuteNonQueryAsync(context.CancellationToken);
                }
                await using var insert = new NpgsqlCommand("""
                    insert into identity.levee_web_refreshes (client_id, key, presented, response, issued_at, expires_at, created_at)
                    values ($1, $2, $3, $4, $5, $6, clock_timestamp())
                    """, connection, transaction);
                insert.Parameters.Add(new() { Value = session.Client });
                insert.Parameters.Add(new() { Value = session.Key });
                insert.Parameters.Add(new() { Value = session.Presented });
                insert.Parameters.Add(new() { Value = Seal(services, parameters) });
                insert.Parameters.Add(new() { Value = now });
                insert.Parameters.Add(new() { Value = response.ExpiresIn is { } seconds ? now.AddSeconds(seconds) : DBNull.Value });
                await insert.ExecuteNonQueryAsync(context.CancellationToken);
            }
            await session.Transaction.CommitAsync(context.CancellationToken);
        }
    }

    /// <summary>Recorded answers past the refresh token's own lifetime: by then OpenIddict refuses it as expired, not as a replay.</summary>
    public static async Task SweepAsync(NpgsqlConnection connection, DateTimeOffset now, TimeSpan lifetime, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("delete from identity.levee_web_refreshes where created_at < $1", connection);
        command.Parameters.Add(new() { Value = now - lifetime - TimeSpan.FromDays(1) });
        await command.ExecuteNonQueryAsync(ct);
    }

    private static IDataProtector Protector(IServiceProvider services) =>
        services.GetRequiredService<IDataProtectionProvider>().CreateProtector("Levee.Identity.WebRefreshes");

    private static byte[] Seal(IServiceProvider services, Dictionary<string, string> parameters) =>
        Protector(services).Protect(JsonSerializer.SerializeToUtf8Bytes(parameters));

    private static Dictionary<string, string> Open(IServiceProvider services, byte[] sealedAnswer) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(Protector(services).Unprotect(sealedAnswer)) ?? [];
}
