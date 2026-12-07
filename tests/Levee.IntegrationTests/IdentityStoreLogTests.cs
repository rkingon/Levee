using Levee.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>Sign-in's stores keep their own SQL out of an app's Information log: its sweep runs every ten minutes.</summary>
public sealed class IdentityStoreLogTests
{
    [Fact]
    public void Each_store_logs_its_executed_commands_at_debug_and_its_failures_as_ever()
    {
        using var source = NpgsqlDataSource.Create("Host=localhost;Database=none");
        var users = new DbContextOptionsBuilder<LeveeUsersDb>();
        var server = new DbContextOptionsBuilder<LeveeIdentityServerDb>();

        Stores.Users(users, source);
        Stores.Server(server, source);

        foreach (var options in new DbContextOptions[] { users.Options, server.Options })
        {
            var warnings = options.FindExtension<CoreOptionsExtension>()!.WarningsConfiguration;
            Assert.Equal(LogLevel.Debug, warnings.GetLevel(RelationalEventId.CommandExecuted));
            Assert.Null(warnings.GetLevel(RelationalEventId.CommandError));
        }
    }
}
