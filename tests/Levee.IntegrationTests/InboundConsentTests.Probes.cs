using System.Collections.Concurrent;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>A mailbox connected under a member's consent, by a tenant or for one of its agents, while its status says it's connected.</summary>
public sealed class MailLine : IAggregateRoot
{
    public Guid Id { get; private set; }

    public string Tenant { get; private set; } = "";

    public string? Agent { get; private set; }

    public OAuthGrant Grant { get; private set; } = OAuthGrant.New();

    public string Status { get; private set; } = "";

    public uint Version { get; private set; }
}

internal sealed class MailLinesDb(DbContextOptions<MailLinesDb> options) : DbContext(options)
{
    public static string Sql { get; } = $"""
        create table mail_lines (id uuid primary key, tenant text not null, agent text, grant_id uuid not null, status text not null);
        {LeveeSchema.Isolation("mail_lines", "tenant")}
        {LeveeSchema.HolderIsolation("mail_lines", "agent")}
        """;

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<MailLine>(e =>
        {
            e.ToTable("mail_lines");
            e.HasKey(l => l.Id);
            e.Property(l => l.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(l => l.Tenant).HasColumnName("tenant");
            e.Property(l => l.Agent).HasColumnName("agent");
            e.Property(l => l.Grant).HasColumnName("grant_id");
            e.Property(l => l.Status).HasColumnName("status");
            e.HasScopeIsolation(l => l.Tenant);
            e.HasScopeHolderIsolation(l => l.Agent);
        });
    }
}

public sealed record MailBody(string Text);

/// <summary>A mailbox's messages kept, processed by no one here: what's asked of it is its cursor.</summary>
internal sealed class MailHooks : IInboundHook<MailBody>
{
    public Task<Result<Unit>> DeliverAsync(MailBody record, InboundDelivery delivery, InboundSender send, CancellationToken ct) => Task.FromResult(Result<Unit>.Success(Unit.Value));
}

/// <summary>
/// A mailbox's poll: each read told what it started from and the consent it was held to, one message a page, its cursor the
/// count of pages read under it.
/// </summary>
internal sealed class MailPoll : IInboundPoll<MailBody>
{
    public static ConcurrentDictionary<Guid, ConcurrentQueue<(string? Cursor, PolledConsent? Consent)>> Seen { get; } = new();

    /// <summary>Run as the mailbox's read is under way, before its page is answered: what changes while a poll reads.</summary>
    public static ConcurrentDictionary<Guid, Func<Task>> During { get; } = new();

    /// <summary>Mailboxes whose next read is refused for good, as a vendor refusing the account does.</summary>
    public static ConcurrentDictionary<Guid, bool> Refusing { get; } = new();

    public async Task<Result<InboundPage<MailBody>>> PollAsync(InboundPoll poll, CancellationToken ct)
    {
        Seen.GetOrAdd(poll.Connection, _ => new()).Enqueue((poll.Cursor, PolledConsent.Current));
        if (During.TryRemove(poll.Connection, out var during))
        {
            await during();
        }
        if (Refusing.TryRemove(poll.Connection, out _))
        {
            return Error.Forbidden("mail.refused", "The vendor refuses this mailbox.");
        }
        var next = (int.Parse(poll.Cursor ?? "0", System.Globalization.CultureInfo.InvariantCulture) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new InboundPage<MailBody>([new InboundPolled<MailBody>($"{poll.Connection:N}-{Guid.CreateVersion7():N}", new MailBody($"page {next}"))], next);
    }
}

[Refuses("access.denied")]
internal sealed class MailAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult<Error?>(Error.Forbidden("access.denied", "No."));
}
