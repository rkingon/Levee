using Examples.Composition;
using Examples.Contracts;
using Levee;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Examples.Tests.Customers;

/// <summary>The app's search, as its Tool migrated it and its Host serves it: a member's search box, through the pipeline.</summary>
public sealed class FindCustomersTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    [Fact]
    public async Task A_member_finds_their_tenants_customer_from_a_misspelt_name_or_a_phone_and_never_another_tenants()
    {
        var (ada, grace) = (new Member("ada", $"acme-{Guid.NewGuid():N}"), new Member("grace", $"globex-{Guid.NewGuid():N}"));
        await AddAsync(ada.Tenant, "José García", "F-150 Parts", "+1 415 555 0123");
        await AddAsync(grace.Tenant, "José García", "Globex", null);

        var misspelt = await Dispatcher.SendAsync(new FindCustomers(ada.Tenant, "jose garica"), ada, Ct);
        var phoned = await Dispatcher.SendAsync(new FindCustomers(ada.Tenant, "(415) 555-0123"), ada, Ct);
        var theirs = await Dispatcher.SendAsync(new FindCustomers(grace.Tenant, "f150"), grace, Ct);

        Assert.Equal(["F-150 Parts"], misspelt.Value.Customers.Select(c => c.Company));
        Assert.Equal(["F-150 Parts"], phoned.Value.Customers.Select(c => c.Company));
        Assert.Empty(theirs.Value.Customers);
    }

    // As the owner, in no tenant's scope: the platform writes every tenant's rows.
    private async Task AddAsync(string tenant, string name, string company, string? phone)
    {
        await using var owner = new NpgsqlConnection(pipeline.Owner);
        await owner.OpenAsync(Ct);
        await using var tx = await owner.BeginTransactionAsync(Ct);
        await using (var platform = new NpgsqlCommand("select set_config('levee.platform', 'on', true)", owner, tx))
        {
            await platform.ExecuteNonQueryAsync(Ct);
        }
        await using var insert = new NpgsqlCommand("""
            insert into customers ("Id", "Tenant", "Name", "Company", "Phone", "Archived") values (gen_random_uuid(), $1, $2, $3, $4, false)
            """, owner, tx)
        {
            Parameters = { new() { Value = tenant }, new() { Value = name }, new() { Value = company }, new() { Value = (object?)phone ?? DBNull.Value } },
        };
        await insert.ExecuteNonQueryAsync(Ct);
        await tx.CommitAsync(Ct);
    }
}
