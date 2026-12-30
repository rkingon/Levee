using System.Data.Common;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Npgsql;

namespace Levee.IntegrationTests;

internal sealed class PagedCustomer
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }

    public required string Name { get; set; }
}

/// <summary>Every kind of navigation a page loads: a collection and a reference, auto-included, and an owned collection.</summary>
internal sealed class PagedOrder
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }

    public required string Title { get; set; }

    public bool Rush { get; set; }

    public bool Archived { get; set; }

    public Guid? CustomerId { get; set; }

    public PagedCustomer? Customer { get; set; }

    public List<PagedLine> Lines { get; init; } = [];

    public List<PagedNote> Notes { get; init; } = [];
}

internal sealed class PagedLine
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }

    public Guid OrderId { get; init; }

    public required string Sku { get; init; }
}

internal sealed class PagedNote
{
    public required string Tenant { get; init; }

    public required string Text { get; init; }
}

internal sealed class PagedTicket
{
    public required string Id { get; init; }

    public required string Tenant { get; init; }

    public required string Subject { get; set; }

    public List<PagedReply> Replies { get; init; } = [];
}

internal sealed class PagedReply
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }

    public required string TicketId { get; init; }

    public required string Body { get; init; }
}

internal sealed class PagedParcel
{
    public int Id { get; init; }

    public required string Tenant { get; init; }

    public required string Label { get; set; }

    public List<PagedStop> Stops { get; init; } = [];
}

internal sealed class PagedStop
{
    public required string Tenant { get; init; }

    public required string Place { get; init; }
}

internal readonly record struct PagedCardId(Guid Value);

internal sealed class PagedCard
{
    public PagedCardId Id { get; init; }

    public required string Tenant { get; init; }

    public required string Name { get; set; }

    public List<PagedEntry> Entries { get; init; } = [];
}

internal sealed class PagedEntry
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }

    public PagedCardId CardId { get; init; }

    public required string Text { get; init; }
}

internal sealed class PagedVisit
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }

    public required string Purpose { get; set; }

    public Guid CustomerId { get; set; }

    public PagedCustomer Customer { get; set; } = null!;

    public Guid HostId { get; set; }

    public PagedCustomer Host { get; set; } = null!;

    public PagedReceipt? Receipt { get; set; }
}

/// <summary>A visit's required dependent, one to one: EF reads it by a left join, so a visit whose receipt is hidden is still returned.</summary>
internal sealed class PagedReceipt
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }

    public Guid VisitId { get; init; }
}

/// <summary>A key of a class without an Equals of its own, compared by EF as its model says.</summary>
internal sealed class PagedTagId(Guid value)
{
    public Guid Value { get; } = value;
}

internal sealed class PagedTag
{
    public required PagedTagId Id { get; init; }

    public required string Tenant { get; init; }

    public required string Name { get; set; }
}

/// <summary>Keyed by a property of the model's alone.</summary>
internal sealed class PagedBadge
{
    public required string Tenant { get; init; }

    public required string Name { get; set; }
}

/// <summary>Searched tables whose rows carry navigations, one of each key type a search reads; every table one tenant's.</summary>
internal sealed class SearchPageDb(DbContextOptions<SearchPageDb> options) : DbContext(options)
{
    public static readonly string[] Tables =
        ["paged_customers", "paged_orders", "paged_lines", "paged_order_notes", "paged_tickets", "paged_replies", "paged_parcels", "paged_parcel_stops", "paged_cards", "paged_entries", "paged_visits", "paged_receipts", "paged_badges", "paged_tags"];

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<PagedCustomer>(e =>
        {
            e.ToTable("paged_customers");
            e.HasKey(c => c.Id);
        });
        modelBuilder.Entity<PagedOrder>(e =>
        {
            e.ToTable("paged_orders");
            e.HasKey(o => o.Id);
            e.HasQueryFilter(o => !o.Archived);
            e.HasOne(o => o.Customer).WithMany().HasForeignKey(o => o.CustomerId);
            e.HasMany(o => o.Lines).WithOne().HasForeignKey(l => l.OrderId);
            e.OwnsMany(o => o.Notes, n => n.ToTable("paged_order_notes"));
            e.Navigation(o => o.Customer).AutoInclude();
            e.Navigation(o => o.Lines).AutoInclude();
            e.HasSearch(s => s.Words(o => o.Title));
        });
        modelBuilder.Entity<PagedLine>(e =>
        {
            e.ToTable("paged_lines");
            e.HasKey(l => l.Id);
        });
        modelBuilder.Entity<PagedTicket>(e =>
        {
            e.ToTable("paged_tickets");
            // A collation that orders apart from ordinal: a page put back in order by .NET's string order would show it.
            e.Property(t => t.Id).UseCollation("en-US-x-icu");
            e.HasKey(t => t.Id);
            e.HasMany(t => t.Replies).WithOne().HasForeignKey(r => r.TicketId);
            e.Navigation(t => t.Replies).AutoInclude();
            e.HasSearch(s => s.Words(t => t.Subject));
        });
        modelBuilder.Entity<PagedReply>(e =>
        {
            e.ToTable("paged_replies");
            e.HasKey(r => r.Id);
        });
        modelBuilder.Entity<PagedParcel>(e =>
        {
            e.ToTable("paged_parcels");
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).ValueGeneratedNever();
            e.OwnsMany(p => p.Stops, s => s.ToTable("paged_parcel_stops"));
            e.HasSearch(s => s.Words(p => p.Label));
        });
        modelBuilder.Entity<PagedCard>(e =>
        {
            e.ToTable("paged_cards");
            e.Property(c => c.Id).HasConversion(id => id.Value, value => new PagedCardId(value));
            e.HasKey(c => c.Id);
            e.HasMany(c => c.Entries).WithOne().HasForeignKey(x => x.CardId);
            e.Navigation(c => c.Entries).AutoInclude();
            e.HasSearch(s => s.Words(c => c.Name));
        });
        modelBuilder.Entity<PagedEntry>(e =>
        {
            e.ToTable("paged_entries");
            e.Property(x => x.CardId).HasConversion(id => id.Value, value => new PagedCardId(value));
            e.HasKey(x => x.Id);
        });
        modelBuilder.Entity<PagedVisit>(e =>
        {
            e.ToTable("paged_visits");
            e.HasKey(v => v.Id);
            e.HasOne(v => v.Customer).WithMany().HasForeignKey(v => v.CustomerId).IsRequired();
            e.HasOne(v => v.Host).WithMany().HasForeignKey(v => v.HostId).IsRequired();
            e.HasOne(v => v.Receipt).WithOne().HasForeignKey<PagedReceipt>(r => r.VisitId);
            e.Navigation(v => v.Customer).AutoInclude();
            e.Navigation(v => v.Host).AutoInclude();
            e.Navigation(v => v.Receipt).AutoInclude().IsRequired();
            e.HasSearch(s => s.Words(v => v.Purpose));
        });
        modelBuilder.Entity<PagedReceipt>(e =>
        {
            e.ToTable("paged_receipts");
            e.HasKey(r => r.Id);
        });
        modelBuilder.Entity<PagedTag>(e =>
        {
            e.ToTable("paged_tags");
            e.Property(t => t.Id).HasConversion(
                new ValueConverter<PagedTagId, Guid>(id => id.Value, value => new PagedTagId(value)),
                new ValueComparer<PagedTagId>((a, b) => a!.Value == b!.Value, id => id.Value.GetHashCode(), id => new PagedTagId(id.Value)));
            e.HasKey(t => t.Id);
            e.HasSearch(s => s.Words(t => t.Name));
        });
        modelBuilder.Entity<PagedBadge>(e =>
        {
            e.ToTable("paged_badges");
            e.Property<Guid>("Id");
            e.HasKey("Id");
            e.HasSearch(s => s.Words(b => b.Name));
        });
    }
}

/// <summary>
/// A search's page of entities with navigations to load (auto-included collections and references, owned collections), as the
/// app's least-privilege role reads it in one tenant's scope: in the search's order, its filters, tracking and tags kept.
/// </summary>
public sealed class SearchPageTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SemaphoreSlim Made = new(1, 1);

    private static string? _app;

    private static int _parcel = Random.Shared.Next(1, 1_000_000) * 1000;

    /// <summary>Four words a search of <c>smith</c> ranks one after another: exact, a prefix, inside a word, one typo.</summary>
    private static readonly string[] Ranked = ["Smith", "Smithers", "Goldsmith", "Smiht"];

    /// <summary>How many children each of <see cref="Ranked"/> has: several, none, one, two.</summary>
    private static readonly int[] Children = [3, 0, 1, 2];

    private async Task<string> AppAsync()
    {
        await Made.WaitAsync(Ct);
        try
        {
            if (_app is null)
            {
                var name = $"page_{Guid.CreateVersion7():N}";
                var app = await postgres.DatabaseAsync(name);
                await using var db = new SearchPageDb(new DbContextOptionsBuilder<SearchPageDb>().UseNpgsql("Host=localhost").Options);
                await PostgresFixture.ExecuteOnAsync(new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString, $"""
                    {SearchTests.Migration(null, db)}
                    {string.Join("\n", SearchPageDb.Tables.Select(t => LeveeSchema.Isolation(t, "Tenant")))}
                    {LeveeSchema.DeclaredSearch(SearchProof.ModelOf<SearchPageDb>())}
                    {LeveeSchema.Grants("app")}
                    """);
                _app = app;
            }
            return _app;
        }
        finally
        {
            Made.Release();
        }
    }

    private static string NewTenant() => $"t{Guid.CreateVersion7():N}";

    /// <summary>As the app's role in <paramref name="tenant"/>'s scope, in one transaction, committed.</summary>
    private async Task InScopeAsync(string tenant, Func<SearchPageDb, Task> work, params IInterceptor[] interceptors)
    {
        await using var connection = new NpgsqlConnection(await AppAsync());
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, Ct);
        await using (var scope = new NpgsqlCommand("select set_config('levee.scope', $1, true)", connection, tx))
        {
            scope.Parameters.AddWithValue(tenant);
            await scope.ExecuteNonQueryAsync(Ct);
        }
        await using (var db = new SearchPageDb(new DbContextOptionsBuilder<SearchPageDb>().UseNpgsql(connection).AddInterceptors(interceptors).Options))
        {
            await db.Database.UseTransactionAsync(tx, Ct);
            await work(db);
            await db.SaveChangesAsync(Ct);
        }
        await tx.CommitAsync(Ct);
    }

    private Task AddAsync(string tenant, params object[] rows) => InScopeAsync(tenant, db =>
    {
        db.AddRange(rows);
        return Task.CompletedTask;
    });

    private async Task<SearchPage<T>> SearchAsync<T>(string tenant, Func<SearchPageDb, IQueryable<T>> query, string text, int take = 20, SearchTypos? typos = null)
        where T : class
    {
        SearchPage<T>? page = null;
        await InScopeAsync(tenant, async db => page = await (typos is { } asked ? query(db).SearchAsync(text, take, asked, Ct) : query(db).SearchAsync(text, take, Ct)));
        return page!;
    }

    /// <summary>Ids in the order ties fall, highest first as Postgres orders a uuid (by its text, not as a Guid compares).</summary>
    private static Guid[] Ids(int count) => [.. Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).OrderByDescending(id => id.ToString(), StringComparer.Ordinal)];

    private static PagedOrder Order(string tenant, Guid id, string title, int lines, PagedCustomer? customer = null) => new()
    {
        Id = id,
        Tenant = tenant,
        Title = title,
        CustomerId = customer?.Id,
        Lines = [.. Enumerable.Range(0, lines).Select(i => new PagedLine { Id = Guid.CreateVersion7(), Tenant = tenant, OrderId = id, Sku = $"sku-{i}" })],
        Notes = [.. Enumerable.Range(0, lines).Select(i => new PagedNote { Tenant = tenant, Text = $"note {i}" })],
    };

    private static PagedCustomer Customer(string tenant, string name) => new() { Id = Guid.CreateVersion7(), Tenant = tenant, Name = name };

    /// <summary>
    /// A call asking its own strictness pages through the same two reads: as typed, the typo's row isn't on the page; forgiven, it
    /// is, last; each row with its auto-included replies.
    /// </summary>
    [Fact]
    public async Task A_call_asking_its_strictness_pages_by_key_with_each_rows_auto_included_collection()
    {
        var tenant = NewTenant();
        var ids = Ids(3);
        PagedTicket Ticket(Guid id, string subject, int replies) => new()
        {
            Id = $"ticket-{id}",
            Tenant = tenant,
            Subject = subject,
            Replies = [.. Enumerable.Range(0, replies).Select(r => new PagedReply { Id = Guid.CreateVersion7(), Tenant = tenant, TicketId = $"ticket-{id}", Body = $"reply {r}" })],
        };
        var (exact, prefix, typo) = (Ticket(ids[2], "Smith refund", 2), Ticket(ids[1], "Smithers refund", 0), Ticket(ids[0], "Smiht refund", 3));
        await AddAsync(tenant, exact, prefix, typo);

        var typed = await SearchAsync(tenant, db => db.Set<PagedTicket>(), "smith", typos: SearchTypos.None);
        var forgiven = await SearchAsync(tenant, db => db.Set<PagedTicket>(), "smith", typos: SearchTypos.Forgiven);

        Assert.Equal([exact.Id, prefix.Id], typed.Rows.Select(t => t.Id));
        Assert.Equal([2, 0], typed.Rows.Select(t => t.Replies.Count));
        Assert.Equal([exact.Id, prefix.Id, typo.Id], forgiven.Rows.Select(t => t.Id));
        Assert.Equal([2, 0, 3], forgiven.Rows.Select(t => t.Replies.Count));
        Assert.All(forgiven.Rows, t => Assert.All(t.Replies, r => Assert.Equal(t.Id, r.TicketId)));
    }

    [Fact]
    public async Task An_auto_included_collection_loads_with_each_row_in_the_searchs_order_none_one_or_several()
    {
        var tenant = NewTenant();
        var ids = Ids(5);
        var tickets = Ranked.Select((word, i) => new PagedTicket
        {
            Id = $"ticket-{ids[i + 1]}",
            Tenant = tenant,
            Subject = $"{word} refund",
            Replies = [.. Enumerable.Range(0, Children[i]).Select(r => new PagedReply { Id = Guid.CreateVersion7(), Tenant = tenant, TicketId = $"ticket-{ids[i + 1]}", Body = $"reply {r}" })],
        }).ToList();
        // A tie with the first whose key differs from it only by case: highest first, the column's collation puts -Z first, ordinal -a.
        var tie = tickets[0].Id + "-a";
        tickets[0] = new PagedTicket { Id = tickets[0].Id + "-Z", Tenant = tenant, Subject = tickets[0].Subject, Replies = [.. tickets[0].Replies.Select(r => new PagedReply { Id = r.Id, Tenant = tenant, TicketId = tickets[0].Id + "-Z", Body = r.Body })] };
        tickets.Add(new PagedTicket { Id = tie, Tenant = tenant, Subject = "Smith refund", Replies = [new() { Id = Guid.CreateVersion7(), Tenant = tenant, TicketId = tie, Body = "tied" }] });
        await AddAsync(tenant, [.. tickets]);
        string[] tied = [tickets[0].Id, tie];

        var all = await SearchAsync(tenant, db => db.Set<PagedTicket>(), "smith");
        var three = await SearchAsync(tenant, db => db.Set<PagedTicket>(), "smith", take: 3);

        Assert.Equal([.. tied, tickets[1].Id, tickets[2].Id, tickets[3].Id], all.Rows.Select(t => t.Id));
        Assert.Equal(tied.Select(id => id == tie ? 1 : 3).Concat([0, 1, 2]), all.Rows.Select(t => t.Replies.Count));
        Assert.All(all.Rows, t => Assert.All(t.Replies, r => Assert.Equal(t.Id, r.TicketId)));
        Assert.False(all.Truncated);
        Assert.Equal([.. tied, tickets[1].Id], three.Rows.Select(t => t.Id));
        Assert.False(three.Truncated);
    }

    /// <summary>
    /// Rows the filters keep only past the first thousand candidates are read on to, each with what it auto-includes and owns,
    /// under the model's query filter and the query's tag, tracked; a page full among the first thousand is the first rows kept.
    /// Neither says truncated.
    /// </summary>
    [Fact]
    public async Task Past_a_thousand_candidates_the_rows_kept_are_read_on_to_with_their_children_tag_and_query_filter()
    {
        var tenant = NewTenant();
        var ids = Ids(1004);
        var orders = ids.Select((id, i) => Order(tenant, id, "Ana Reyes", i % 3)).ToList();
        // The three lowest keys, past the first thousand: rush, rush but archived, rush.
        foreach (var i in new[] { 1001, 1002, 1003 })
        {
            orders[i].Rush = true;
        }
        orders[1002].Archived = true;
        await AddAsync(tenant, [.. orders]);
        var commands = new BetweenReads(() => Task.CompletedTask);

        SearchPage<PagedOrder>? rush = null;
        var tracked = false;
        await InScopeAsync(tenant, async db =>
        {
            rush = await db.Set<PagedOrder>().Where(o => o.Rush).TagWith("past the cap").SearchAsync("ana reyes", 20, Ct);
            tracked = rush.Rows.All(o => db.Entry(o).State == EntityState.Unchanged);
        }, commands);
        var page = await SearchAsync(tenant, db => db.Set<PagedOrder>(), "ana reyes", take: 20);

        Assert.Equal([ids[1001], ids[1003]], rush!.Rows.Select(o => o.Id));
        Assert.False(rush.Truncated);
        Assert.Equal([2, 1], rush.Rows.Select(o => o.Lines.Count));
        Assert.All(rush.Rows, o => Assert.Equal(o.Lines.Count, o.Notes.Count));
        Assert.True(tracked);
        Assert.Equal(2, commands.Commands.Count(c => c.Contains("levee_search_", StringComparison.Ordinal)));
        Assert.Equal(3, commands.Commands.Count);
        Assert.All(commands.Commands, c => Assert.Contains("past the cap", c, StringComparison.Ordinal));
        Assert.Equal(ids.Take(20), page.Rows.Select(o => o.Id));
        Assert.False(page.Truncated);
    }

    /// <summary>
    /// A required reference EF reads by an inner join: a row whose principal the caller can't see is one EF never returns, so it
    /// gives way, before the page is taken, to the next; each of two references to one type alike. A required dependent is read by
    /// a left join, so a row whose dependent is hidden is returned without it.
    /// </summary>
    [Fact]
    public async Task An_auto_included_required_reference_loads_with_each_row_and_a_row_whose_principal_is_hidden_gives_way_to_the_next()
    {
        var (tenant, other) = (NewTenant(), NewTenant());
        var (acme, globex) = (Customer(tenant, "Acme"), Customer(other, "Globex"));
        await AddAsync(other, globex);
        var ids = Ids(4);
        await AddAsync(tenant, acme,
            new PagedVisit { Id = ids[3], Tenant = tenant, Purpose = "Smith audit", CustomerId = acme.Id, HostId = globex.Id },
            new PagedVisit { Id = ids[2], Tenant = tenant, Purpose = "Smithers audit", CustomerId = globex.Id, HostId = acme.Id },
            new PagedVisit { Id = ids[1], Tenant = tenant, Purpose = "Goldsmith audit", CustomerId = acme.Id, HostId = acme.Id },
            new PagedVisit { Id = ids[0], Tenant = tenant, Purpose = "Smiht audit", CustomerId = acme.Id, HostId = acme.Id });
        await AddAsync(other, new PagedReceipt { Id = Guid.CreateVersion7(), Tenant = other, VisitId = ids[1] });

        var first = await SearchAsync(tenant, db => db.Set<PagedVisit>(), "smith", take: 1);
        var all = await SearchAsync(tenant, db => db.Set<PagedVisit>(), "smith");
        var ignoring = await SearchAsync(tenant, db => db.Set<PagedVisit>().IgnoreAutoIncludes(), "smith", take: 1);

        Assert.Equal([ids[1]], first.Rows.Select(v => v.Id));
        Assert.Null(first.Rows[0].Receipt);
        Assert.Equal([ids[1], ids[0]], all.Rows.Select(v => v.Id));
        Assert.All(all.Rows, v => Assert.Equal(("Acme", "Acme"), (v.Customer.Name, v.Host.Name)));
        // Not loaded, the reference hides nothing.
        Assert.Equal([ids[3]], ignoring.Rows.Select(v => v.Id));
    }

    [Fact]
    public async Task A_key_of_a_class_compared_as_the_model_says_is_read_untracked_in_order()
    {
        var tenant = NewTenant();
        var ids = Ids(4);
        await AddAsync(tenant, [.. Ranked.Select((word, i) => new PagedTag { Id = new PagedTagId(ids[3 - i]), Tenant = tenant, Name = $"{word} tag" })]);

        var page = await SearchAsync(tenant, db => db.Set<PagedTag>().AsNoTracking(), "smith");

        Assert.Equal(Ranked.Select(w => $"{w} tag"), page.Rows.Select(t => t.Name));
    }

    [Fact]
    public async Task A_key_of_the_models_alone_is_read_untracked_in_order()
    {
        var tenant = NewTenant();
        await InScopeAsync(tenant, db =>
        {
            foreach (var word in Ranked)
            {
                db.Add(new PagedBadge { Tenant = tenant, Name = $"{word} badge" }).Property("Id").CurrentValue = Guid.CreateVersion7();
            }
            return Task.CompletedTask;
        });

        var page = await SearchAsync(tenant, db => db.Set<PagedBadge>().AsNoTracking(), "smith", take: 3);

        Assert.Equal(Ranked.Take(3).Select(w => $"{w} badge"), page.Rows.Select(b => b.Name));
    }

    [Fact]
    public async Task An_owned_collection_loads_with_each_row_keyed_by_an_integer()
    {
        var tenant = NewTenant();
        var parcels = Ranked.Select((word, i) => new PagedParcel
        {
            Id = Interlocked.Increment(ref _parcel),
            Tenant = tenant,
            Label = $"{word} crate",
            Stops = [.. Enumerable.Range(0, Children[i]).Select(s => new PagedStop { Tenant = tenant, Place = $"stop {s}" })],
        }).ToList();
        await AddAsync(tenant, [.. parcels]);

        var page = await SearchAsync(tenant, db => db.Set<PagedParcel>(), "smith", take: 3);

        Assert.Equal(parcels.Take(3).Select(p => p.Id), page.Rows.Select(p => p.Id));
        Assert.Equal([3, 0, 1], page.Rows.Select(p => p.Stops.Count));
    }

    [Fact]
    public async Task An_auto_included_collection_loads_with_each_row_keyed_by_a_converted_value()
    {
        var tenant = NewTenant();
        var ids = Ids(4);
        var cards = Ranked.Select((word, i) => new PagedCard
        {
            Id = new PagedCardId(ids[i]),
            Tenant = tenant,
            Name = $"{word} card",
            Entries = [.. Enumerable.Range(0, Children[i]).Select(x => new PagedEntry { Id = Guid.CreateVersion7(), Tenant = tenant, CardId = new PagedCardId(ids[i]), Text = $"entry {x}" })],
        }).ToList();
        await AddAsync(tenant, [.. cards]);

        var page = await SearchAsync(tenant, db => db.Set<PagedCard>(), "smith");

        Assert.Equal(cards.Select(c => c.Id), page.Rows.Select(c => c.Id));
        Assert.Equal(Children, page.Rows.Select(c => c.Entries.Count));
    }

    [Fact]
    public async Task A_row_with_a_collection_a_reference_and_an_owned_collection_loads_them_all_in_order()
    {
        var tenant = NewTenant();
        var acme = Customer(tenant, "Acme");
        var ids = Ids(4);
        var orders = Ranked.Select((word, i) => Order(tenant, ids[i], $"{word} order", Children[i], i % 2 == 0 ? acme : null)).ToList();
        await AddAsync(tenant, [acme, .. orders]);

        var page = await SearchAsync(tenant, db => db.Set<PagedOrder>(), "smith");

        Assert.Equal(ids, page.Rows.Select(o => o.Id));
        Assert.Equal(Children, page.Rows.Select(o => o.Lines.Count));
        Assert.Equal(Children, page.Rows.Select(o => o.Notes.Count));
        Assert.Equal(["Acme", null, "Acme", null], page.Rows.Select(o => o.Customer?.Name));
        Assert.False(page.Truncated);
    }

    [Fact]
    public async Task A_model_query_filter_and_the_apps_filters_on_the_row_and_through_its_navigations_hold()
    {
        var tenant = NewTenant();
        var (acme, globex) = (Customer(tenant, "Acme"), Customer(tenant, "Globex"));
        var ids = Ids(4);
        var archived = Order(tenant, ids[0], "Smith archived", 1, acme);
        archived.Archived = true;
        var rush = Order(tenant, ids[1], "Smith rush", 2, acme);
        rush.Rush = true;
        var plain = Order(tenant, ids[2], "Smith plain", 1, globex);
        var other = Order(tenant, ids[3], "Smith other", 0, globex);
        await AddAsync(tenant, acme, globex, archived, rush, plain, other);

        var unfiltered = await SearchAsync(tenant, db => db.Set<PagedOrder>(), "smith");
        var notRush = await SearchAsync(tenant, db => db.Set<PagedOrder>().Where(o => !o.Rush), "smith");
        var ofAcme = await SearchAsync(tenant, db => db.Set<PagedOrder>().Where(o => o.Customer!.Name == "Acme"), "smith");
        var withLines = await SearchAsync(tenant, db => db.Set<PagedOrder>().Where(o => o.Lines.Any(l => l.Sku == "sku-1")), "smith");
        var narrowed = await SearchAsync(tenant, db => db.Set<PagedOrder>().Where(o => o.Lines.Any()), "smith", take: 1);

        Assert.Equal([ids[1], ids[2], ids[3]], unfiltered.Rows.Select(o => o.Id));
        Assert.Equal([ids[2], ids[3]], notRush.Rows.Select(o => o.Id));
        Assert.Equal([ids[1]], ofAcme.Rows.Select(o => o.Id));
        Assert.Equal(2, ofAcme.Rows[0].Lines.Count);
        Assert.Equal([ids[1]], withLines.Rows.Select(o => o.Id));
        Assert.Equal([ids[1]], narrowed.Rows.Select(o => o.Id));
    }

    [Fact]
    public async Task No_tracking_tracking_and_ignored_auto_includes_are_kept_on_the_read()
    {
        var tenant = NewTenant();
        var acme = Customer(tenant, "Acme");
        var id = Guid.CreateVersion7();
        await AddAsync(tenant, acme, Order(tenant, id, "Smith order", 2, acme));

        await InScopeAsync(tenant, async db =>
        {
            var page = await db.Set<PagedOrder>().AsNoTracking().SearchAsync("smith", 20, Ct);
            Assert.Equal((2, 2, "Acme"), (page.Rows[0].Lines.Count, page.Rows[0].Notes.Count, page.Rows[0].Customer?.Name));
            Assert.Empty(db.ChangeTracker.Entries());
        });
        await InScopeAsync(tenant, async db =>
        {
            var tracked = await db.Set<PagedOrder>().IgnoreAutoIncludes().SingleAsync(o => o.Id == id, Ct);
            tracked.Title = "Edited here";
            var page = await db.Set<PagedOrder>().SearchAsync("smith", 20, Ct);
            // Identity resolution, as any tracked read: the instance already tracked, its edit kept, its navigations loaded.
            Assert.Same(tracked, page.Rows.Single());
            Assert.Equal(("Edited here", 2), (tracked.Title, tracked.Lines.Count));
            db.ChangeTracker.Clear();
        });
        await InScopeAsync(tenant, async db =>
        {
            db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
            var page = await db.Set<PagedOrder>().AsTracking().SearchAsync("smith", 20, Ct);
            Assert.Equal(2, page.Rows[0].Lines.Count);
            Assert.Same(page.Rows[0], db.ChangeTracker.Entries<PagedOrder>().Single().Entity);
            Assert.Equal(2, db.ChangeTracker.Entries<PagedLine>().Count());
        });
        await InScopeAsync(tenant, async db =>
        {
            var page = await db.Set<PagedOrder>().IgnoreAutoIncludes().SearchAsync("smith", 20, Ct);
            Assert.Equal([id], page.Rows.Select(o => o.Id));
            Assert.Empty(page.Rows[0].Lines);
            Assert.Null(page.Rows[0].Customer);
            // Owned types aren't auto-includes: they're part of the row.
            Assert.Equal(2, page.Rows[0].Notes.Count);
        });
    }

    [Fact]
    public async Task Another_tenants_rows_and_children_never_appear()
    {
        var (tenant, other) = (NewTenant(), NewTenant());
        var id = Guid.CreateVersion7();
        await AddAsync(tenant, Order(tenant, id, "Smith order", 1));
        await AddAsync(other, Order(other, Guid.CreateVersion7(), "Smith order", 3), Customer(other, "Globex"));
        // Another tenant's line pointing at this tenant's order: a key's check reads past the policy, a search's read never does.
        await AddAsync(other, new PagedLine { Id = Guid.CreateVersion7(), Tenant = other, OrderId = id, Sku = "theirs" });

        var page = await SearchAsync(tenant, db => db.Set<PagedOrder>(), "smith");

        Assert.Equal([id], page.Rows.Select(o => o.Id));
        Assert.Equal(["sku-0"], page.Rows[0].Lines.Select(l => l.Sku));
        Assert.All(page.Rows[0].Notes, n => Assert.Equal(tenant, n.Tenant));
    }

    /// <summary>
    /// Read committed, the rows are read by key in a snapshot after the page's: a row deleted or no longer kept by the filters in
    /// between is dropped, never returned as it was, and the page isn't filled again from past its take.
    /// </summary>
    [Fact]
    public async Task A_row_deleted_or_no_longer_kept_after_the_page_was_ranked_is_dropped_and_the_rest_keep_their_order_and_tags()
    {
        var tenant = NewTenant();
        var ids = Ids(5);
        await AddAsync(tenant, [.. Ranked.Select((word, i) => Order(tenant, ids[i], $"{word} order", Children[i])), Order(tenant, ids[4], "Smith order", 1)]);
        var between = new BetweenReads(async () =>
        {
            await using var connection = new NpgsqlConnection(await AppAsync());
            await connection.OpenAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(Ct);
            foreach (var (sql, value) in new (string, object)[]
            {
                ("select set_config('levee.scope', $1, true)", tenant),
                ("""delete from paged_orders where "Id" = $1""", ids[0]),
                ("""update paged_orders set "Archived" = true where "Id" = $1""", ids[1]),
                ("""update paged_orders set "Rush" = true where "Id" = $1""", ids[4]),
            })
            {
                await using var write = new NpgsqlCommand(sql, connection, tx);
                write.Parameters.AddWithValue(value);
                await write.ExecuteNonQueryAsync(Ct);
            }
            await tx.CommitAsync(Ct);
        });

        SearchPage<PagedOrder>? page = null;
        List<string> paged = [], empty = [];
        await InScopeAsync(tenant, async db =>
        {
            var gone = await db.Set<PagedOrder>().SingleAsync(o => o.Id == ids[0], Ct);
            between.Commands.Clear();
            page = await db.Set<PagedOrder>().Where(o => !o.Rush).TagWith("paged probe").SearchAsync("smith", 4, Ct);
            Assert.DoesNotContain(gone, page.Rows);
            paged = [.. between.Commands];
            Assert.Empty((await db.Set<PagedOrder>().SearchAsync("zzzq", 4, Ct)).Rows);
            empty = [.. between.Commands.Skip(paged.Count)];
        }, between);

        // Ranked Smith (ids[0], ids[4]), Smithers, Goldsmith, then Smiht past the take: only Goldsmith is left of the page.
        Assert.Equal([ids[2]], page!.Rows.Select(o => o.Id));
        Assert.False(page.Truncated);
        Assert.Equal(2, paged.Count);
        Assert.All(paged, c => Assert.Contains("paged probe", c, StringComparison.Ordinal));
        Assert.Contains("= ANY (", paged[1], StringComparison.Ordinal);
        // No row kept, no second read.
        Assert.Single(empty);
    }

    /// <summary>Runs a write on its own connection once, as the search's first statement has answered, and keeps each command's text.</summary>
    private sealed class BetweenReads(Func<Task> write) : DbCommandInterceptor
    {
        private bool _written;

        public List<string> Commands { get; } = [];

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            if (!_written && command.CommandText.Contains("levee_search", StringComparison.Ordinal))
            {
                _written = true;
                await write();
            }
            return result;
        }
    }
}
