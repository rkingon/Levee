using Npgsql;

namespace Examples.Tests.Declared;

/// <summary>What the database holds, past row-level security: rows no operation of the app's writes, seeded as the owner.</summary>
internal static class Owner
{
    public static async Task<object?> RunAsync(PipelineFixture pipeline, string sql, CancellationToken ct)
    {
        await using var owner = new NpgsqlConnection(pipeline.Owner);
        await owner.OpenAsync(ct);
        await using var transaction = await owner.BeginTransactionAsync(ct);
        await using (var platform = new NpgsqlCommand("select set_config('levee.platform', 'on', true)", owner, transaction))
        {
            await platform.ExecuteNonQueryAsync(ct);
        }
        await using var command = new NpgsqlCommand(sql, owner, transaction);
        var value = await command.ExecuteScalarAsync(ct);
        await transaction.CommitAsync(ct);
        return value;
    }

    /// <summary>Until what a job does is done, or 30 seconds: a job runs on the Host's worker, not inside the send.</summary>
    public static async Task Until(Func<Task<bool>> done, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await done() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, ct);
        }
        Assert.True(await done());
    }
}
