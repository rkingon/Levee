using Examples.Adapters;
using Examples.Composition;
using Levee;
using Levee.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests.Notes;

// begin-snippet: test-operation
// A write the app never makes, declared by this Test project alone so the database's refusal of it is proved through the
// pipeline.
[Operation("test.notes.write_elsewhere", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record WriteNoteElsewhere(string Tenant, string Elsewhere) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class WriteNoteElsewhereHandler(AppDbContext db) : IOperationHandler<WriteNoteElsewhere, int>
{
    public async Task<Result<int>> HandleAsync(WriteNoteElsewhere operation, OperationContext context, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync(
            $"insert into notes (\"Id\", \"Tenant\", \"Text\", \"CreatedAt\") values ({Guid.CreateVersion7()}, {operation.Elsewhere}, 'x', now())", ct);
}

[Collection(PipelineFixture.Name)]
public sealed class WriteElsewhereTests(PipelineFixture pipeline)
{
    [Fact]
    public async Task The_database_refuses_a_row_written_into_another_tenant()
    {
        var ada = new Member("ada", $"acme-{Guid.NewGuid():N}");

        var written = await pipeline.Host.Services.GetRequiredService<Dispatcher>()
            .SendAsync(new WriteNoteElsewhere(ada.Tenant, $"globex-{Guid.NewGuid():N}"), ada, TestContext.Current.CancellationToken);

        Outcomes.Failed(written, ErrorKind.Forbidden, LeveeErrors.ScopeViolation);
    }
}
// end-snippet
