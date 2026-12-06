using Examples.Contracts;
using Examples.Composition;
using Levee;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Examples.Tests;

/// <summary>An operator's credential is held to the operators the platform keeps, which the Tool seeds first.</summary>
[Collection(PipelineFixture.Name)]
public sealed class OperatorAdmissionTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    [Fact]
    public async Task An_operator_the_platform_doesnt_keep_is_refused_and_one_it_keeps_is_admitted()
    {
        var (stranger, kept) = (new Operator($"ops-{Guid.NewGuid():N}"), new Operator($"ops-{Guid.NewGuid():N}"));
        await using (var owner = new NpgsqlConnection(pipeline.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var seed = new NpgsqlCommand($"""
                begin;
                select set_config('levee.platform', 'on', true);
                insert into operators ("Id", "Subject", "AddedAt") values (gen_random_uuid(), '{kept.Subject}', now());
                commit;
                """, owner);
            await seed.ExecuteNonQueryAsync(Ct);
        }

        var refused = await Dispatcher.SendAsync(new ListTenants(), stranger, Ct);
        var admitted = await Dispatcher.SendAsync(new ListTenants(), kept, Ct);

        Assert.Equal((ErrorKind.Forbidden, "access.not_an_operator"), (refused.Error!.Kind, refused.Error.Code));
        Assert.True(admitted.IsSuccess, admitted.Error?.Message);
    }
}
