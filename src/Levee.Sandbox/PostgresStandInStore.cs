using System.Globalization;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.Sandbox;

/// <summary>
/// The sandbox's stand-in state, in its database. What a provider's call reads and keeps, and every capture, runs on a
/// connection beside any operation's, in a pool of its own, committed at once: a stand-in may keep from a read operation,
/// and a delivery captured stays captured whatever its operation then does, as the vendor would have it. A control's choice
/// and reset run in the operation that made them, where there is one, so they hold once it commits.
/// </summary>
internal sealed class PostgresStandInStore(IServiceProvider services) : IStandInStore
{
    public ValueTask<string?> ScenarioAsync(string provider, CancellationToken ct) =>
        BesideAsync(async (connection, schema) =>
        {
            await using var command = new NpgsqlCommand($"select {schema}.levee_standin_scenario($1)", connection) { Parameters = { new() { Value = provider } } };
            return await command.ExecuteScalarAsync(ct) as string;
        }, ct);

    public ValueTask ChooseAsync(string provider, string? scenario, CancellationToken ct) =>
        ControlAsync("levee_standin_choose", provider, scenario, ct);

    public ValueTask<StandInState> StateAsync(string provider, string person, CancellationToken ct) =>
        BesideAsync(async (connection, schema) =>
        {
            await using var command = new NpgsqlCommand($"select o_state, o_generation from {schema}.levee_standin_state($1, $2)", connection)
            {
                Parameters = { new() { Value = provider }, new() { Value = person } },
            };
            await using var read = await command.ExecuteReaderAsync(ct);
            await read.ReadAsync(ct);
            return new StandInState(read.IsDBNull(0) ? null : read.GetString(0), Text(read.GetInt64(1)));
        }, ct);

    public ValueTask<bool> KeepAsync(string provider, string person, string state, string generation, CancellationToken ct)
    {
        if (!long.TryParse(generation, NumberStyles.None, CultureInfo.InvariantCulture, out var expected))
        {
            return ValueTask.FromResult(false);
        }
        return BesideAsync(async (connection, schema) =>
        {
            await using var command = new NpgsqlCommand($"select {schema}.levee_standin_keep($1, $2, $3, $4)", connection)
            {
                Parameters = { new() { Value = provider }, new() { Value = person }, new() { Value = state }, new() { Value = expected } },
            };
            return await command.ExecuteScalarAsync(ct) is true;
        }, ct);
    }

    public ValueTask ResetAsync(string provider, string? person, CancellationToken ct) =>
        ControlAsync("levee_standin_reset", provider, person, ct);

    public ValueTask<string> GenerationAsync(string provider, CancellationToken ct) =>
        BesideAsync(async (connection, schema) =>
        {
            await using var command = new NpgsqlCommand($"select {schema}.levee_standin_generation($1)", connection) { Parameters = { new() { Value = provider } } };
            return Text((long)(await command.ExecuteScalarAsync(ct))!);
        }, ct);

    public ValueTask<byte[]?> CaptureAsync(CapturedDelivery delivery, CancellationToken ct) =>
        BesideAsync(async (connection, schema) =>
        {
            var send = delivery.Send;
            await using var command = new NpgsqlCommand(
                $"select {schema}.levee_standin_capture($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13)", connection)
            {
                Parameters =
                {
                    new() { Value = send.Id },
                    new() { Value = send.CallId },
                    new() { Value = send.Channel.ToString() },
                    new() { Value = send.Provider },
                    new() { Value = send.Action },
                    new() { Value = send.To.ToArray() },
                    new() { Value = (object?)send.Subject ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text },
                    new() { Value = (object?)send.Text ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text },
                    new() { Value = (object?)send.Html ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text },
                    new() { Value = send.At },
                    new() { Value = send.CodeBearing },
                    new() { Value = delivery.Refused },
                    new() { Value = (object?)delivery.Answer ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Bytea },
                },
            };
            return await command.ExecuteScalarAsync(ct) as byte[];
        }, ct);

    public ValueTask<IReadOnlyList<DevSend>> CapturedAsync(int last, CancellationToken ct) =>
        SendsAsync("levee_standin_captured($1)", [last], ct);

    public ValueTask<IReadOnlyList<DevSend>> CodesAsync(string to, int last, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(to);
        return SendsAsync("levee_standin_codes($1, $2)", [to.Trim(), last], ct);
    }

    private ValueTask<IReadOnlyList<DevSend>> SendsAsync(string function, object[] arguments, CancellationToken ct) =>
        BesideAsync<IReadOnlyList<DevSend>>(async (connection, schema) =>
        {
            await using var command = new NpgsqlCommand($"select * from {schema}.{function}", connection);
            foreach (var argument in arguments)
            {
                command.Parameters.Add(new() { Value = argument });
            }
            await using var read = await command.ExecuteReaderAsync(ct);
            var sends = new List<DevSend>();
            while (await read.ReadAsync(ct))
            {
                sends.Add(new DevSend(read.GetString(0), read.GetString(1), Enum.Parse<DevChannel>(read.GetString(2)), read.GetString(3), read.GetString(4),
                    read.GetFieldValue<string[]>(5), read.IsDBNull(6) ? null : read.GetString(6), read.IsDBNull(7) ? null : read.GetString(7),
                    read.IsDBNull(8) ? null : read.GetString(8), read.GetFieldValue<DateTimeOffset>(9), read.GetBoolean(10)));
            }
            return sends;
        }, ct);

    /// <summary>A control's change: in its operation's transaction where it runs in one, else on its own.</summary>
    private async ValueTask ControlAsync(string function, string provider, string? value, CancellationToken ct)
    {
        if ((AmbientOperation.Current as OperationContext)?.Unit is PostgresUnitOfWork { Context: var db }
            && db.Database.CurrentTransaction?.GetDbTransaction() is NpgsqlTransaction tx)
        {
            await using var inOperation = new NpgsqlCommand($"select {db.LeveeSchemaName()}.{function}($1, $2)", (NpgsqlConnection)db.Database.GetDbConnection(), tx)
            {
                Parameters = { new() { Value = provider }, new() { Value = (object?)value ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text } },
            };
            await inOperation.ExecuteNonQueryAsync(ct);
            return;
        }
        await BesideAsync(async (connection, schema) =>
        {
            await using var command = new NpgsqlCommand($"select {schema}.{function}($1, $2)", connection)
            {
                Parameters = { new() { Value = provider }, new() { Value = (object?)value ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text } },
            };
            await command.ExecuteNonQueryAsync(ct);
            return true;
        }, ct);
    }

    /// <summary>
    /// <paramref name="run"/> on a connection of its own, beside whatever operation is running: the app's context's database and
    /// schema, as a Host's own scope resolves them, the same for every call wherever it runs.
    /// </summary>
    private async ValueTask<T> BesideAsync<T>(Func<NpgsqlConnection, string, Task<T>> run, CancellationToken ct)
    {
        NpgsqlConnection connection;
        string schema;
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DbContext>();
            schema = db.LeveeSchemaName();
            connection = await PostgresUnitOfWork.BesideConnectionAsync(db, ct);
        }
        await using (connection)
        {
            await connection.OpenAsync(ct);
            return await run(connection, schema);
        }
    }

    private static string Text(long generation) => generation.ToString(CultureInfo.InvariantCulture);
}
