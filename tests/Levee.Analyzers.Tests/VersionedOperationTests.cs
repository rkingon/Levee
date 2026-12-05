using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>LEVEE114: an edit held to the version its caller saw writes, and loads the root it changes; so does a write held to a root it read.</summary>
public sealed class VersionedOperationTests
{
    private static Task<Probe.Output> Compile(string role, string code, params MetadataReference[] more) =>
        Probe.CompileAsync(role, code, "App." + role, [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, .. more]);

    private static string Edit(string effects, bool names = true) => $$"""
        using System;
        using Levee;
        [Operation("notes.edit", "member"{{effects}})]
        public sealed record EditNote(Guid Id, string Tenant, string Text, uint Version) : IOperation<int>, IScopedOperation, {{(names ? "IVersionedOperation<Guid>" : "IVersionedOperation")}}
        {
            string IScopedOperation.ScopeKey => Tenant;
            uint IVersionedOperation.ExpectedVersion => Version;
            {{(names ? "Guid IVersionedOperation<Guid>.RootId => Id;" : "")}}
        }
        """;

    [Theory]
    [InlineData("", true)]
    [InlineData(", Effects = Effects.Write, Idempotency = Idempotency.Idempotent", false)]
    public async Task A_versioned_operation_writes(string effects, bool refused)
    {
        var contracts = await Compile("Contracts", Edit(effects));

        Assert.Equal(refused ? ["LEVEE114"] : [], contracts.Ids.Distinct());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task A_versioned_operation_names_the_root_it_edits(bool names, bool refused)
    {
        var contracts = await Compile("Contracts", Edit(", Effects = Effects.Write, Idempotency = Idempotency.Idempotent", names));

        Assert.Equal(refused ? ["LEVEE114"] : [], contracts.Ids.Distinct());
        if (refused)
        {
            Assert.Contains("doesn't name the root it edits", contracts.Errors.Single().GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
    }

    private static string Derived(string effects) => $$"""
        using System;
        using Levee;
        [Operation("teams.roster", "member"{{effects}})]
        public sealed record PublishRoster(Guid Team, string Tenant, uint Version) : IOperation<int>, IScopedOperation, IReadVersionedOperation<Guid>
        {
            string IScopedOperation.ScopeKey => Tenant;
            Guid IReadVersionedOperation<Guid>.ReadRootId => Team;
            uint IReadVersionedOperation<Guid>.ReadVersion => Version;
        }
        """;

    [Theory]
    [InlineData("", true)]
    [InlineData(", Effects = Effects.Read", true)]
    [InlineData(", Effects = Effects.Write, Idempotency = Idempotency.Idempotent", false)]
    public async Task A_write_held_to_a_root_it_read_writes(string effects, bool refused)
    {
        var contracts = await Compile("Contracts", Derived(effects));

        Assert.Equal(refused ? ["LEVEE114"] : [], contracts.Ids.Distinct());
        if (refused)
        {
            Assert.Contains("held to the version of a root it read", contracts.Errors.Single().GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task One_operation_may_edit_one_root_and_be_held_to_another_it_read()
    {
        var contracts = await Compile("Contracts", """
            using System;
            using Levee;
            [Operation("teams.rename_after", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            public sealed record RenameAfter(Guid Team, Guid Other, string Tenant, uint Version, uint OtherVersion)
                : IOperation<int>, IScopedOperation, IVersionedOperation<Guid>, IReadVersionedOperation<Guid>
            {
                string IScopedOperation.ScopeKey => Tenant;
                uint IVersionedOperation.ExpectedVersion => Version;
                Guid IVersionedOperation<Guid>.RootId => Team;
                Guid IReadVersionedOperation<Guid>.ReadRootId => Other;
                uint IReadVersionedOperation<Guid>.ReadVersion => OtherVersion;
            }
            """);

        Assert.Empty(contracts.Errors);
    }

    [Fact]
    public async Task How_its_handler_reaches_the_root_is_left_to_the_application()
    {
        var contracts = await Compile("Contracts", Edit(", Effects = Effects.Write, Idempotency = Idempotency.Idempotent"));
        var domain = await Compile("Domain", "public sealed class Note : Levee.IAggregateRoot;");

        // Through a helper of Application's that holds the repository: held at run time, not by the build.
        var application = await Compile("Application", """
            using Levee;
            using System.Threading;
            using System.Threading.Tasks;
            public interface INotes : IRepository<Note>;
            internal sealed class NoteStore(INotes notes)
            {
                public INotes Notes => notes;
            }
            internal sealed class EditNoteHandler(NoteStore store) : IOperationHandler<EditNote, int>
            {
                public Task<Result<int>> HandleAsync(EditNote operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<int>>(1);
            }
            """, contracts.Reference(), domain.Reference());

        Assert.Empty(application.Errors);
    }
}
