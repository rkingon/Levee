using Examples.Composition;
using Examples.Contracts;
using Levee;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Examples.Tests.Declared;

/// <summary>A receipt printed once under its send id, as its job sends it: a second run finds the marker landed and prints nothing.</summary>
[Collection(PipelineFixture.Name)]
public sealed class ReceiptsTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_receipt_is_printed_once_under_its_send_id()
    {
        var ada = new Member("ada", $"acme-{Guid.NewGuid():N}");
        var order = Guid.CreateVersion7();
        var dispatcher = pipeline.Host.Services.GetRequiredService<Dispatcher>();

        var printed = await dispatcher.SendAsync(new PrintReceipt(order, ada.Tenant, $"receipt:{order}"), ada, Ct);
        var again = await dispatcher.SendAsync(new PrintReceipt(order, ada.Tenant, $"receipt:{order}"), ada, Ct);

        Assert.True(printed.IsSuccess && again.IsSuccess);
        await using var owner = NpgsqlDataSource.Create(pipeline.Owner);
        await using var state = owner.CreateCommand($"select state from levee_once where key = 'receipt:{order}'");
        Assert.Equal("landed", await state.ExecuteScalarAsync(Ct));
    }
}
