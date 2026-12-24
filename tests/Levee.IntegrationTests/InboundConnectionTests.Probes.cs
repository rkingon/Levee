using System.Text.Json;
using Levee.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>A vendor's webhook key, as it issued it: its own record, rotated apart from any other credential of the connection.</summary>
[Credential]
public sealed partial record HookKey([property: Secret] string Secret);

/// <summary>
/// A connection's webhook keys, two slots of one record: a rotation writes the one that isn't the newest, so both verify until
/// the overlap ends and the older is cleared. No sealed value ever changes column.
/// </summary>
public abstract class HookLine : IAggregateRoot
{
    public Sealed<HookKey>? KeyA { get; private set; }

    public Sealed<HookKey>? KeyB { get; private set; }

    public bool NewestB { get; private set; }

    public bool Enabled { get; private set; } = true;

    public uint Version { get; private set; }

    public void Rotate(HookKey next)
    {
        if (KeyA is null && KeyB is null || NewestB)
        {
            KeyA = Sealed.Of(next);
            NewestB = false;
        }
        else
        {
            KeyB = Sealed.Of(next);
            NewestB = true;
        }
    }

    public void EndOverlap()
    {
        if (NewestB)
        {
            KeyA = null;
        }
        else
        {
            KeyB = null;
        }
    }

    public void Disable() => Enabled = false;

    public void Enable() => Enabled = true;

    public void Disconnect() => (KeyA, KeyB) = (null, null);
}

/// <summary>A project's line: its table isolated by scope, its project read back lowercased by the model, as the store's own text binds it.</summary>
public sealed class ProjectLine : HookLine
{
    public Guid Id { get; private set; }

    public string Project { get; private set; } = "";

    public static ProjectLine Of(Guid id, string project) => new() { Id = id, Project = project };
}

/// <summary>An organization's line: its table a parent's, keyed by a typed id, its owner a column named otherwise, one vendor account's profile.</summary>
public sealed class OrgLine : HookLine
{
    public OrgLineId Id { get; private set; }

    public string Organization { get; private set; } = "";

    public string Profile { get; private set; } = "";

    public static OrgLine Of(Guid id, string organization, string profile) => new() { Id = new(id), Organization = organization, Profile = profile };
}

public readonly record struct OrgLineId(Guid Value);

/// <summary>A vendor account the platform holds, one table for every vendor's.</summary>
public sealed class PlatformAccount : HookLine
{
    public Guid Id { get; private set; }

    public string Vendor { get; private set; } = "";

    public static PlatformAccount Of(Guid id, string vendor) => new() { Id = id, Vendor = vendor };
}

/// <summary>A tenant's line, shared by its modes: its table isolated by the scope's partition.</summary>
public sealed class ModeLine : HookLine
{
    public Guid Id { get; private set; }

    public string Tenant { get; private set; } = "";

    public static ModeLine Of(Guid id, string tenant) => new() { Id = id, Tenant = tenant };
}

/// <summary>A project's site: a second kind of connection a source keeps, in a table of its own, its Guids free to match a line's.</summary>
public sealed class SiteLine : HookLine
{
    public Guid Id { get; private set; }

    public string Project { get; private set; } = "";

    public static SiteLine Of(Guid id, string project) => new() { Id = id, Project = project };
}

/// <summary>A project's line its model's query filter hides once it's turned off.</summary>
public sealed class FilteredLine : HookLine
{
    public Guid Id { get; private set; }

    public string Project { get; private set; } = "";

    public static FilteredLine Of(Guid id, string project) => new() { Id = id, Project = project };
}

/// <summary>A number under a project's line, polled on its own: an aggregate of its own, its owner the project's.</summary>
public sealed class LineNumber : IAggregateRoot
{
    public Guid Id { get; private set; }

    public Guid Line { get; private set; }

    public string Project { get; private set; } = "";

    public string Number { get; private set; } = "";

    public bool Active { get; private set; }

    public uint Version { get; private set; }
}

/// <summary>A text a project's line sent, its status tracked with the vendor by its age until it settles.</summary>
public sealed class SentText : IAggregateRoot
{
    public Guid Id { get; private set; }

    public Guid Line { get; private set; }

    public string Project { get; private set; } = "";

    public string VendorId { get; private set; } = "";

    public DateTimeOffset SentAt { get; private set; }

    public string Status { get; private set; } = "";

    public bool Settled { get; private set; }

    public uint Version { get; private set; }

    private static readonly string[] Order = ["queued", "sent", "delivered", "failed"];

    /// <summary>A status never moves back: a later one's write stays whatever an earlier one's retry writes after.</summary>
    public void Track(string status)
    {
        if (Array.IndexOf(Order, status) > Array.IndexOf(Order, Status))
        {
            Status = status;
            Settled = status is "delivered" or "failed";
        }
    }
}

/// <summary>A channel under a project's line, polled on its own, keyed by the vendor's bytes.</summary>
public sealed class LineChannel : IAggregateRoot
{
    public byte[] Id { get; private set; } = [];

    public Guid Line { get; private set; }

    public string Project { get; private set; } = "";

    public string Name { get; private set; } = "";

    public bool Active { get; private set; }

    public uint Version { get; private set; }
}

/// <summary>A text whose age the model keeps as Unix seconds, through a converter.</summary>
public sealed class AgedText : IAggregateRoot
{
    public Guid Id { get; private set; }

    public Guid Line { get; private set; }

    public string Project { get; private set; } = "";

    public string VendorId { get; private set; } = "";

    public DateTimeOffset SentAt { get; private set; }

    public uint Version { get; private set; }
}

/// <summary>A thread under a project's line, polled on its own, keyed by the moment the vendor opened it.</summary>
public sealed class LineThread : IAggregateRoot
{
    public DateTimeOffset Id { get; private set; }

    public Guid Line { get; private set; }

    public string Project { get; private set; } = "";

    public string Name { get; private set; } = "";

    public bool Active { get; private set; }

    public uint Version { get; private set; }
}

/// <summary>A label under a project's line, polled on its own, its vendor name kept through a converter.</summary>
public sealed class LineLabel : IAggregateRoot
{
    public Guid Id { get; private set; }

    public Guid Line { get; private set; }

    public string Project { get; private set; } = "";

    public string Name { get; private set; } = "";

    public bool Active { get; private set; }

    public uint Version { get; private set; }
}

/// <summary>An extension under a project's line, polled on its own: one retired is hidden by its model's query filter.</summary>
public sealed class LineExtension : IAggregateRoot
{
    public Guid Id { get; private set; }

    public Guid Line { get; private set; }

    public string Project { get; private set; } = "";

    public string Name { get; private set; } = "";

    public bool Active { get; private set; }

    public uint Version { get; private set; }
}

/// <summary>
/// A code under a project's line, polled on its own, keyed by a number kept as text: a key kept before the converter ("007") reads
/// as the number it is and is written back otherwise, and one past what the number holds doesn't read.
/// </summary>
public sealed class LineCode : IAggregateRoot
{
    public int Id { get; private set; }

    public Guid Line { get; private set; }

    public string Project { get; private set; } = "";

    public string Name { get; private set; } = "";

    public bool Active { get; private set; }

    public uint Version { get; private set; }
}

/// <summary>A converter that refuses a name kept before it, marked <c>!</c>: what a retired row may still hold.</summary>
public static class LegacyName
{
    public static string Read(string stored) => stored.StartsWith('!') ? throw new FormatException("A name from before the converter.") : stored;
}

/// <summary>A project's conversation with one sender, started by the first text the sender sends: one per sender.</summary>
public sealed class Conversation : IAggregateRoot
{
    public Guid Id { get; private set; }

    public string Project { get; private set; } = "";

    public string Sender { get; private set; } = "";

    public int Received { get; private set; }

    public uint Version { get; private set; }

    public static Conversation Start(Guid id, string project, string sender) => new() { Id = id, Project = project, Sender = sender };

    public void Receive() => Received++;
}

/// <summary>A tenant's line the platform keeps: read by its modes, written by the platform alone (EnableScopePartitionReadOnly).</summary>
public sealed class KeptLine : HookLine
{
    public Guid Id { get; private set; }

    public string Tenant { get; private set; } = "";

    public static KeptLine Of(Guid id, string tenant) => new() { Id = id, Tenant = tenant };
}

/// <summary>A line on a table with a policy of its own beside Levee's: no isolation a delivery can be bound to.</summary>
public sealed class RogueLine : HookLine
{
    public Guid Id { get; private set; }

    public string Tenant { get; private set; } = "";
}

/// <summary>A root its context doesn't map.</summary>
public sealed class UnmappedLine : HookLine
{
    public Guid Id { get; private set; }
}

internal sealed class InboundRootsDb(DbContextOptions<InboundRootsDb> options) : DbContext(options)
{
    public static string Sql { get; } = $"""
        create table projects (id text primary key, organization text not null);
        {LeveeSchema.ParentIsolation("projects", "organization")}
        {LeveeSchema.ScopeParents("projects", "id", "organization")}
        create table project_lines (id uuid primary key, project text not null, key_a bytea, key_b bytea, newest_b boolean not null, enabled boolean not null);
        {LeveeSchema.Isolation("project_lines", "project")}
        create table org_lines (id uuid primary key, org_id text not null, profile text not null, key_a bytea, key_b bytea, newest_b boolean not null, enabled boolean not null);
        {LeveeSchema.ParentIsolation("org_lines", "org_id")}
        create table platform_accounts (id uuid primary key, vendor text not null, key_a bytea, key_b bytea, newest_b boolean not null, enabled boolean not null);
        {LeveeSchema.Shared("platform_accounts")}
        create table mode_lines (id uuid primary key, tenant text not null, key_a bytea, key_b bytea, newest_b boolean not null, enabled boolean not null);
        {LeveeSchema.PartitionIsolation("mode_lines", "tenant")}
        create table kept_lines (id uuid primary key, tenant text not null, key_a bytea, key_b bytea, newest_b boolean not null, enabled boolean not null);
        {LeveeSchema.PartitionReadOnly("kept_lines", "tenant")}
        create table rogue_lines (id uuid primary key, tenant text not null, key_a bytea, key_b bytea, newest_b boolean not null, enabled boolean not null);
        {LeveeSchema.Isolation("rogue_lines", "tenant")}
        create policy rogue_reads on rogue_lines for select using (true);
        create table site_lines (id uuid primary key, project text not null, key_a bytea, key_b bytea, newest_b boolean not null, enabled boolean not null);
        {LeveeSchema.Isolation("site_lines", "project")}
        create table filtered_lines (id uuid primary key, project text not null, key_a bytea, key_b bytea, newest_b boolean not null, enabled boolean not null);
        {LeveeSchema.Isolation("filtered_lines", "project")}
        create table line_numbers (id uuid primary key, line uuid not null, project text not null, number text not null, active boolean not null);
        {LeveeSchema.Isolation("line_numbers", "project")}
        create table sent_texts (id uuid primary key, line uuid not null, project text not null, vendor_id text not null, sent_at timestamptz not null,
          status text not null, settled boolean not null);
        {LeveeSchema.Isolation("sent_texts", "project")}
        create table line_channels (id bytea primary key, line uuid not null, project text not null, name text not null, active boolean not null);
        {LeveeSchema.Isolation("line_channels", "project")}
        create table aged_texts (id uuid primary key, line uuid not null, project text not null, vendor_id text not null, sent_at bigint not null);
        {LeveeSchema.Isolation("aged_texts", "project")}
        create table line_threads (id timestamptz primary key, line uuid not null, project text not null, name text not null, active boolean not null);
        {LeveeSchema.Isolation("line_threads", "project")}
        create table line_labels (id uuid primary key, line uuid not null, project text not null, name text not null, active boolean not null);
        {LeveeSchema.Isolation("line_labels", "project")}
        create table line_extensions (id uuid primary key, line uuid not null, project text not null, name text not null, active boolean not null);
        {LeveeSchema.Isolation("line_extensions", "project")}
        create table line_codes (id text primary key, line uuid not null, project text not null, name text not null, active boolean not null);
        {LeveeSchema.Isolation("line_codes", "project")}
        create table conversations (id uuid primary key, project text not null, sender text not null, received integer not null, unique (project, sender));
        {LeveeSchema.Isolation("conversations", "project")}
        create table hooks (id uuid primary key, scope text not null, source text not null, event_id text not null, body text not null);
        {LeveeSchema.Isolation("hooks", "scope")}
        create table platform_hooks (id uuid primary key, source text not null, event_id text not null, body text not null);
        {LeveeSchema.Shared("platform_hooks")}
        """;

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<ProjectLine>(e =>
        {
            Line(e, "project_lines");
            e.HasKey(l => l.Id);
            e.Property(l => l.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(l => l.Project).HasColumnName("project").HasConversion(p => p, p => p.ToLowerInvariant());
        });
        modelBuilder.Entity<OrgLine>(e =>
        {
            Line(e, "org_lines");
            e.HasKey(l => l.Id);
            e.Property(l => l.Id).HasColumnName("id").HasConversion(id => id.Value, v => new OrgLineId(v)).ValueGeneratedNever();
            e.Property(l => l.Organization).HasColumnName("org_id");
            e.Property(l => l.Profile).HasColumnName("profile");
        });
        modelBuilder.Entity<PlatformAccount>(e =>
        {
            Line(e, "platform_accounts");
            e.HasKey(l => l.Id);
            e.Property(l => l.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(l => l.Vendor).HasColumnName("vendor");
        });
        modelBuilder.Entity<ModeLine>(e =>
        {
            Line(e, "mode_lines");
            e.HasKey(l => l.Id);
            e.Property(l => l.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(l => l.Tenant).HasColumnName("tenant");
        });
        modelBuilder.Entity<SiteLine>(e =>
        {
            Line(e, "site_lines");
            e.HasKey(l => l.Id);
            e.Property(l => l.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(l => l.Project).HasColumnName("project");
        });
        modelBuilder.Entity<LineNumber>(e =>
        {
            e.ToTable("line_numbers");
            e.HasKey(n => n.Id);
            e.Property(n => n.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(n => n.Line).HasColumnName("line");
            e.Property(n => n.Project).HasColumnName("project");
            e.Property(n => n.Number).HasColumnName("number");
            e.Property(n => n.Active).HasColumnName("active");
        });
        modelBuilder.Entity<SentText>(e =>
        {
            e.ToTable("sent_texts");
            e.HasKey(t => t.Id);
            e.Property(t => t.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(t => t.Line).HasColumnName("line");
            e.Property(t => t.Project).HasColumnName("project");
            e.Property(t => t.VendorId).HasColumnName("vendor_id");
            e.Property(t => t.SentAt).HasColumnName("sent_at");
            e.Property(t => t.Status).HasColumnName("status");
            e.Property(t => t.Settled).HasColumnName("settled");
        });
        modelBuilder.Entity<LineChannel>(e =>
        {
            e.ToTable("line_channels");
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.Line).HasColumnName("line");
            e.Property(c => c.Project).HasColumnName("project");
            e.Property(c => c.Name).HasColumnName("name");
            e.Property(c => c.Active).HasColumnName("active");
        });
        modelBuilder.Entity<AgedText>(e =>
        {
            e.ToTable("aged_texts");
            e.HasKey(t => t.Id);
            e.Property(t => t.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(t => t.Line).HasColumnName("line");
            e.Property(t => t.Project).HasColumnName("project");
            e.Property(t => t.VendorId).HasColumnName("vendor_id");
            e.Property(t => t.SentAt).HasColumnName("sent_at").HasConversion(at => at.ToUnixTimeSeconds(), seconds => DateTimeOffset.FromUnixTimeSeconds(seconds));
        });
        modelBuilder.Entity<LineThread>(e =>
        {
            e.ToTable("line_threads");
            e.HasKey(t => t.Id);
            e.Property(t => t.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(t => t.Line).HasColumnName("line");
            e.Property(t => t.Project).HasColumnName("project");
            e.Property(t => t.Name).HasColumnName("name");
            e.Property(t => t.Active).HasColumnName("active");
        });
        modelBuilder.Entity<LineLabel>(e =>
        {
            e.ToTable("line_labels");
            e.HasKey(l => l.Id);
            e.Property(l => l.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(l => l.Line).HasColumnName("line");
            e.Property(l => l.Project).HasColumnName("project");
            e.Property(l => l.Name).HasColumnName("name").HasConversion(name => "stored:" + name, stored => stored.Substring("stored:".Length));
            e.Property(l => l.Active).HasColumnName("active");
        });
        modelBuilder.Entity<LineExtension>(e =>
        {
            e.ToTable("line_extensions");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(x => x.Line).HasColumnName("line");
            e.Property(x => x.Project).HasColumnName("project");
            e.Property(x => x.Name).HasColumnName("name").HasConversion(name => name, stored => LegacyName.Read(stored));
            e.Property(x => x.Active).HasColumnName("active");
            e.HasQueryFilter(x => x.Active);
        });
        modelBuilder.Entity<LineCode>(e =>
        {
            e.ToTable("line_codes");
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever()
                .HasConversion(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture), stored => int.Parse(stored, System.Globalization.CultureInfo.InvariantCulture));
            e.Property(c => c.Line).HasColumnName("line");
            e.Property(c => c.Project).HasColumnName("project");
            e.Property(c => c.Name).HasColumnName("name").HasConversion(name => name, stored => LegacyName.Read(stored));
            e.Property(c => c.Active).HasColumnName("active");
        });
        modelBuilder.Entity<Conversation>(e =>
        {
            e.ToTable("conversations");
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.Project).HasColumnName("project");
            e.Property(c => c.Sender).HasColumnName("sender");
            e.Property(c => c.Received).HasColumnName("received");
        });
        modelBuilder.Entity<FilteredLine>(e =>
        {
            Line(e, "filtered_lines");
            e.HasKey(l => l.Id);
            e.Property(l => l.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(l => l.Project).HasColumnName("project");
            e.HasQueryFilter(l => l.Enabled);
        });
        modelBuilder.Entity<KeptLine>(e =>
        {
            Line(e, "kept_lines");
            e.HasKey(l => l.Id);
            e.Property(l => l.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(l => l.Tenant).HasColumnName("tenant");
        });
        modelBuilder.Entity<RogueLine>(e =>
        {
            Line(e, "rogue_lines");
            e.HasKey(l => l.Id);
            e.Property(l => l.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(l => l.Tenant).HasColumnName("tenant");
        });
    }

    private static void Line<TLine>(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<TLine> e, string table)
        where TLine : HookLine
    {
        e.ToTable(table);
        e.Property(l => l.KeyA).HasColumnName("key_a");
        e.Property(l => l.KeyB).HasColumnName("key_b");
        e.Property(l => l.NewestB).HasColumnName("newest_b");
        e.Property(l => l.Enabled).HasColumnName("enabled");
    }
}

/// <summary>The lines and what their deliveries write, through the operation's own context.</summary>
[Port]
public interface IHookLines
{
    void Add(HookLine line);

    Task<HookLine?> FindAsync(string kind, Guid id, CancellationToken ct);

    Task WriteAsync(Guid id, string scope, string source, string eventId, string body, CancellationToken ct);

    Task WritePlatformAsync(Guid id, string source, string eventId, string body, CancellationToken ct);

    /// <summary>A sent text's status, tracked on its aggregate as read.</summary>
    Task TrackAsync(string vendorId, string status, CancellationToken ct);

    /// <summary>A text from <paramref name="sender"/>, counted on its conversation, which the first text starts.</summary>
    Task ReceiveAsync(Guid id, string project, string sender, CancellationToken ct);

    /// <summary>A conversation with <paramref name="sender"/> started, never looked for first.</summary>
    void Start(Guid id, string project, string sender);
}

[Adapter]
internal sealed class EfHookLines(InboundRootsDb db) : IHookLines
{
    public void Add(HookLine line) => db.Add((object)line);

    public async Task<HookLine?> FindAsync(string kind, Guid id, CancellationToken ct) => kind switch
    {
        "project" => await db.Set<ProjectLine>().SingleOrDefaultAsync(l => l.Id == id, ct),
        "org" => await db.Set<OrgLine>().SingleOrDefaultAsync(l => l.Id == new OrgLineId(id), ct),
        "platform" => await db.Set<PlatformAccount>().SingleOrDefaultAsync(l => l.Id == id, ct),
        "mode" => await db.Set<ModeLine>().SingleOrDefaultAsync(l => l.Id == id, ct),
        "site" => await db.Set<SiteLine>().SingleOrDefaultAsync(l => l.Id == id, ct),
        "kept" => await db.Set<KeptLine>().SingleOrDefaultAsync(l => l.Id == id, ct),
        "filtered" => await db.Set<FilteredLine>().SingleOrDefaultAsync(l => l.Id == id, ct),
        _ => null,
    };

    public async Task TrackAsync(string vendorId, string status, CancellationToken ct)
    {
        var text = await db.Set<SentText>().SingleAsync(t => t.VendorId == vendorId, ct);
        await Racing.ArriveAsync(vendorId, ct);
        text.Track(status);
    }

    public async Task ReceiveAsync(Guid id, string project, string sender, CancellationToken ct)
    {
        var conversation = await db.Set<Conversation>().SingleOrDefaultAsync(c => c.Sender == sender, ct);
        await Racing.ArriveAsync(sender, ct);
        if (conversation is null)
        {
            conversation = Conversation.Start(id, project, sender);
            db.Add(conversation);
        }
        conversation.Receive();
    }

    public void Start(Guid id, string project, string sender) => db.Add(Conversation.Start(id, project, sender));

    public Task WriteAsync(Guid id, string scope, string source, string eventId, string body, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"insert into hooks (id, scope, source, event_id, body) values ({id}, {scope}, {source}, {eventId}, {body})", ct);

    public Task WritePlatformAsync(Guid id, string source, string eventId, string body, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"insert into platform_hooks (id, source, event_id, body) values ({id}, {source}, {eventId}, {body})", ct);
}

/// <summary>A line connected, its key rotated, its overlap ended, turned off or disconnected: the platform's setup, in any owner's rows.</summary>
[Operation("probe.hook_line", "root.setup", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ChangeHookLine(string Kind, Guid Id, string Change, string? Owner = null, [property: Secret] string? Secret = null, string? Account = null)
    : IOperation<Unit>;

internal sealed class ChangeHookLineHandler(IHookLines lines) : IOperationHandler<ChangeHookLine, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ChangeHookLine operation, OperationContext context, CancellationToken ct)
    {
        if (operation.Change == "connect")
        {
            HookLine line = operation.Kind switch
            {
                "project" => ProjectLine.Of(operation.Id, operation.Owner!),
                "org" => OrgLine.Of(operation.Id, operation.Owner!, operation.Account!),
                "platform" => PlatformAccount.Of(operation.Id, operation.Owner!),
                "site" => SiteLine.Of(operation.Id, operation.Owner!),
                "kept" => KeptLine.Of(operation.Id, operation.Owner!),
                "filtered" => FilteredLine.Of(operation.Id, operation.Owner!),
                _ => ModeLine.Of(operation.Id, operation.Owner!),
            };
            if (operation.Secret is { } first)
            {
                line.Rotate(new HookKey(first));
            }
            lines.Add(line);
            return Unit.Value;
        }
        var found = await lines.FindAsync(operation.Kind, operation.Id, ct);
        switch (operation.Change)
        {
            case "rotate":
                found!.Rotate(new HookKey(operation.Secret!));
                break;
            case "end-overlap":
                found!.EndOverlap();
                break;
            case "disable":
                found!.Disable();
                break;
            case "enable":
                found!.Enable();
                break;
            default:
                found!.Disconnect();
                break;
        }
        return Unit.Value;
    }
}

/// <summary>A delivery's write in a scope: a project's, a partition's subscope, wherever the hook says.</summary>
[Operation("probe.hook_record", "root.hook", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RecordHook(string Scope, string Source, string EventId, string Body) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class RecordHookHandler(IHookLines lines) : IOperationHandler<RecordHook, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RecordHook operation, OperationContext context, CancellationToken ct)
    {
        await lines.WriteAsync(context.NewId(), operation.Scope, operation.Source, operation.EventId, operation.Body, ct);
        return Unit.Value;
    }
}

/// <summary>A sent text's status, as its vendor reports it, written in the text's project.</summary>
[Operation("probe.sent_status", "root.hook", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record TrackSentText(string Scope, string VendorId, string Status) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class TrackSentTextHandler(IHookLines lines) : IOperationHandler<TrackSentText, Unit>
{
    public async Task<Result<Unit>> HandleAsync(TrackSentText operation, OperationContext context, CancellationToken ct)
    {
        await lines.TrackAsync(operation.VendorId, operation.Status, ct);
        return Unit.Value;
    }
}

/// <summary>A text from a sender, counted on the conversation it starts or continues, in the line's project.</summary>
[Operation("probe.text_received", "root.hook", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ReceiveText(string Scope, string Sender) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class ReceiveTextHandler(IHookLines lines) : IOperationHandler<ReceiveText, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ReceiveText operation, OperationContext context, CancellationToken ct)
    {
        await lines.ReceiveAsync(context.NewId(), operation.Scope, operation.Sender, ct);
        return Unit.Value;
    }
}

/// <summary>A conversation with a sender started outright: a second for the same sender is a duplicate whatever runs first.</summary>
[Operation("probe.conversation_started", "root.hook", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record StartConversation(string Scope, string Sender) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class StartConversationHandler(IHookLines lines) : IOperationHandler<StartConversation, Unit>
{
    public Task<Result<Unit>> HandleAsync(StartConversation operation, OperationContext context, CancellationToken ct)
    {
        lines.Start(context.NewId(), operation.Scope, operation.Sender);
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

/// <summary>A delivery's write that leaves the hook's record to a job: what the job writes is still the connection's.</summary>
[Operation("probe.hook_later", "root.hook", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RecordHookLater(string Scope, string Source, string EventId, string Body) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class RecordHookLaterHandler(IJobs jobs) : IOperationHandler<RecordHookLater, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RecordHookLater operation, OperationContext context, CancellationToken ct)
    {
        var queued = await jobs.EnqueueAsync(new RecordHook(operation.Scope, operation.Source, operation.EventId, operation.Body), null, ct);
        return queued.IsSuccess ? Unit.Value : queued.Error;
    }
}

/// <summary>A platform account's delivery's write, in no tenant's scope.</summary>
[Operation("probe.hook_platform", "root.platform", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RecordPlatformHook(string Source, string EventId, string Body) : IOperation<Unit>;

internal sealed class RecordPlatformHookHandler(IHookLines lines) : IOperationHandler<RecordPlatformHook, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RecordPlatformHook operation, OperationContext context, CancellationToken ct)
    {
        await lines.WritePlatformAsync(context.NewId(), operation.Source, operation.EventId, operation.Body, ct);
        return Unit.Value;
    }
}

/// <summary>
/// Each connection's caller granted by its kind and source: the platform's setup, a scope's or a parent's connection, and only
/// the CMS's platform account among the system's, by its subject's source.
/// </summary>
[Refuses("access.denied")]
internal sealed class HookLineAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult((request.Operation.Access, request.Principal) switch
        {
            ("root.setup", SystemPrincipal { Subject: "setup" }) => null,
            ("root.hook", ConnectionInScope { Source: "projects" or "modes" or "kept" or "sockets" or "lines" or "statuses" or "multi" or "inbox" or "starts" or "threads" or "aged" or "labels" or "codes" or "extensions" or "extensions-where" or "filtered" or "filtered-where" or "versioned" }) => null,
            ("root.hook", ConnectionUnderParent { Source: "orgs" or "telnyx" or "telnyx-now" }) => null,
            // A job a project's connection enqueued: its own authority, never the system's.
            ("root.hook", JobPrincipal { System: false } job) when job.Subject.StartsWith("connection/projects/", StringComparison.Ordinal)
                || job.Subject.StartsWith("connection/modes/", StringComparison.Ordinal) => null,
            ("root.platform", SystemPrincipal s) when s.Subject.StartsWith("connection/cms/", StringComparison.Ordinal) => null,
            _ => Error.Forbidden("access.denied", "No."),
        });
}

/// <summary>What a vendor posts: the project it's for, the account that signed it, and its text.</summary>
public sealed record HookBody(string? Project, string? Account, string Text);

/// <summary>Standard Webhooks, each delivery written where its body names, as its source.</summary>
internal abstract class HookSource(string name) : IInboundSource<HookBody>
{
    public virtual string? EventId(InboundEnvelope envelope) => InboundSignatures.StandardWebhooksId(envelope);

    public virtual bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => InboundSignatures.StandardWebhooks(envelope, material, now);

    public virtual async Task<Result<Unit>> DeliverAsync(HookBody record, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var written = record.Text == "later"
            ? await send.WriteAsync("record", new RecordHookLater(record.Project!, name, delivery.EventId, record.Text), ct)
            : await send.WriteAsync("record", new RecordHook(record.Project!, name, delivery.EventId, record.Text), ct);
        return written.IsSuccess ? Unit.Value : written.Error;
    }
}

internal sealed class ProjectHooks() : HookSource("projects");

internal sealed class FilteredHooks() : HookSource("filtered");

internal sealed class WhereFilteredHooks() : HookSource("filtered-where");

/// <summary>A connection's poll that finds nothing: whether it reads at all is what's asked of it.</summary>
internal sealed class EmptyPoll : IInboundPoll<HookBody>
{
    public Task<Result<InboundPage<HookBody>>> PollAsync(InboundPoll poll, CancellationToken ct) =>
        Task.FromResult<Result<InboundPage<HookBody>>>(new InboundPage<HookBody>([], poll.Cursor));
}

/// <summary>A partition's line: written where the body names, or, naming none, in the partition's live scope.</summary>
internal class ModeHooks(string name = "modes") : HookSource(name)
{
    public override Task<Result<Unit>> DeliverAsync(HookBody record, InboundDelivery delivery, InboundSender send, CancellationToken ct) =>
        base.DeliverAsync(record.Project is null ? record with { Project = WorkScope.Partitioned(delivery.Partition!, "live") } : record, delivery, send, ct);
}

/// <summary>A line the platform keeps for a partition: bound as a partition's own line is.</summary>
internal sealed class KeptHooks() : ModeHooks("kept");

/// <summary>One vendor account's key signs every organization's profile: the profile the signed body names is the line's, or it isn't verified.</summary>
internal sealed class OrgHooks() : HookSource("orgs")
{
    public override bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) =>
        base.Verify(envelope, material, now)
        && JsonSerializer.Deserialize<HookBody>(envelope.Body.Span, JsonSerializerOptions.Web)?.Account is { } signed && signed == material.Account;
}

/// <summary>
/// An organization's line signed as Telnyx signs, Ed25519 over "{timestamp}|{body}", its keys the vendor's public keys, one
/// signing every profile. Its fixture was signed at a fixed instant, so it's verified as of then.
/// </summary>
internal sealed class TelnyxHooks() : HookSource("telnyx")
{
    private static readonly DateTimeOffset SignedAt = DateTimeOffset.FromUnixTimeSeconds(1765132200);

    public override string? EventId(InboundEnvelope envelope)
    {
        using var body = JsonDocument.Parse(envelope.Body);
        return body.RootElement.GetProperty("id").GetString();
    }

    public override bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) =>
        InboundSignatures.Ed25519(envelope, material, SignedAt, "telnyx-signature-ed25519", InboundSignatureText.Base64, "telnyx-timestamp", "|")
        && JsonSerializer.Deserialize<HookBody>(envelope.Body.Span, JsonSerializerOptions.Web)?.Account is { } signed && signed == material.Account;
}

/// <summary>As Telnyx signs, verified at the Host's own time: what a test signs fresh (LeveeEd25519Webhook) posts through its route.</summary>
internal sealed class TelnyxNowHooks() : HookSource("telnyx-now")
{
    public override string? EventId(InboundEnvelope envelope)
    {
        using var body = JsonDocument.Parse(envelope.Body);
        return body.RootElement.GetProperty("id").GetString();
    }

    public override bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) =>
        InboundSignatures.Ed25519(envelope, material, now, "telnyx-signature-ed25519", InboundSignatureText.Base64, "telnyx-timestamp", "|")
        && JsonSerializer.Deserialize<HookBody>(envelope.Body.Span, JsonSerializerOptions.Web)?.Account is { } signed && signed == material.Account;
}

internal sealed class CmsHooks() : HookSource("cms")
{
    public override async Task<Result<Unit>> DeliverAsync(HookBody record, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var written = await send.WriteAsync("record", new RecordPlatformHook("cms", delivery.EventId, record.Text), ct);
        return written.IsSuccess ? Unit.Value : written.Error;
    }
}

/// <summary>Another source on the same platform account: its caller is the system too, named apart, which the policy doesn't grant.</summary>
internal sealed class SchedulerHooks() : HookSource("scheduler")
{
    public override async Task<Result<Unit>> DeliverAsync(HookBody record, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var written = await send.WriteAsync("record", new RecordPlatformHook("scheduler", delivery.EventId, record.Text), ct);
        return written.IsSuccess ? Unit.Value : written.Error;
    }
}

internal sealed class RogueHooks() : HookSource("rogue");

internal sealed class UnmappedHooks() : HookSource("unmapped");

/// <summary>
/// The key ring, counting every open of a sealed credential, and, once a test says, failing them as a KMS that doesn't answer
/// does: every other purpose (the inbox's seal, its jobs') still opens.
/// </summary>
internal sealed class CountingRing(IDataProtectionProvider ring) : IDataProtectionProvider
{
    private int _opens;

    public bool Unreachable { get; set; }

    /// <summary>The ring fails as a sealed credential's protector is made, as one whose key store is read then does.</summary>
    public bool UnreachableAsMade { get; set; }

    public int Opens => Volatile.Read(ref _opens);

    public IDataProtector CreateProtector(string purpose) => UnreachableAsMade && purpose == "Levee.Sealed.v1"
        ? throw new System.Security.Cryptography.CryptographicException("An error occurred during a cryptographic operation.", new IOException("The key store didn't answer."))
        : new Protector(this, ring.CreateProtector(purpose), purpose == "Levee.Sealed.v1");

    private sealed class Protector(CountingRing ring, IDataProtector inner, bool sealedCredential) : IDataProtector
    {
        public IDataProtector CreateProtector(string purpose) => new Protector(ring, inner.CreateProtector(purpose), sealedCredential);

        public byte[] Protect(byte[] plaintext) => inner.Protect(plaintext);

        public byte[] Unprotect(byte[] protectedData)
        {
            if (!sealedCredential)
            {
                return inner.Unprotect(protectedData);
            }
            Interlocked.Increment(ref ring._opens);
            return ring.Unreachable
                ? throw new System.Security.Cryptography.CryptographicException("An error occurred during a cryptographic operation.", new IOException("The KMS didn't answer."))
                : inner.Unprotect(protectedData);
        }
    }
}
