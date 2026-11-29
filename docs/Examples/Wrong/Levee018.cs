// fires: LEVEE018
// role: Adapter
using Npgsql;

namespace Examples.Wrong.Levee018;

internal sealed class SqlNotes(string connectionString)
{
    // begin-snippet: levee018-wrong
    public async Task<long> CountAsync(CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("select count(*) from notes", connection);
        return (long)(await command.ExecuteScalarAsync(ct))!;
    }
    // end-snippet
}
