namespace Levee.Analyzers.Tests;

public sealed partial class RuleTests
{
    private const string DataSources = """
        namespace System.Data.Common
        {
            public abstract class DbConnection { }
            public abstract class DbDataSource { public DbConnection OpenConnection() => null!; public object CreateCommand(string? commandText = null) => null!; }
        }
        namespace Npgsql { public sealed class NpgsqlConnection : System.Data.Common.DbConnection { public NpgsqlConnection(string s) { } } }
        namespace System.Transactions { public sealed class TransactionScope : System.IDisposable { public void Dispose() { } } }
        public static class Db { public static int ExecuteSqlRaw(string sql) => 0; }
        """;

    [Theory]
    [InlineData("Adapter", """Db.ExecuteSqlRaw("select set_config('levee.scope', 'globex', true)");""", "LEVEE004")]
    [InlineData("Adapter", """var key = "levee.platform"; Db.ExecuteSqlRaw("select set_config(" + key + ", 'on', true)");""", "LEVEE004")]
    [InlineData("Adapter", """Db.ExecuteSqlRaw("select set_config('levee.subject', 'eve@globex', true)");""", "LEVEE004")]
    [InlineData("Adapter", """var key = "levee.system"; Db.ExecuteSqlRaw("select set_config(" + key + ", 'on', true)");""", "LEVEE004")]
    [InlineData("Adapter", """Db.ExecuteSqlRaw("select set_config('levee.caller_scope', 'globex', true)");""", "LEVEE004")]
    [InlineData("Adapter", """Db.ExecuteSqlRaw("select set_config('levee.parent', '=globex', true)");""", "LEVEE004")]
    [InlineData("Adapter", """Db.ExecuteSqlRaw("select set_config('levee.holder', 'agent:2', true)");""", "LEVEE004")]
    [InlineData("Adapter", """var key = "levee.holders"; Db.ExecuteSqlRaw("select set_config(" + key + ", 'any', true)");""", "LEVEE004")]
    [InlineData("Adapter", """Db.ExecuteSqlRaw("select set_config('levee.caller_holder', 'agent:2', true)");""", "LEVEE004")]
    [InlineData("Adapter", """Db.ExecuteSqlRaw("select current_setting('levee.holder', true)");""", null)]
    [InlineData("Adapter", """Db.ExecuteSqlRaw("select current_setting('levee.subject', true)");""", null)]
    [InlineData("Adapter", """Db.ExecuteSqlRaw("select current_setting('levee.parent', true)");""", null)]
    [InlineData("Adapter", """using var scope = new System.Transactions.TransactionScope();""", "LEVEE004")]
    [InlineData("Adapter", """_ = new Npgsql.NpgsqlConnection("Host=db");""", "LEVEE018")]
    [InlineData("Adapter", """System.Data.Common.DbDataSource source = null!; source.OpenConnection();""", "LEVEE018")]
    [InlineData("Tool", """_ = new Npgsql.NpgsqlConnection("Host=db"); Db.ExecuteSqlRaw("select set_config('levee.scope', 'x', true)");""", null)]
    [InlineData("Adapter", """Db.ExecuteSqlRaw("select current_setting('app.locale', true)");""", null)]
    public async Task The_scope_and_the_transaction_are_the_unit_of_works_alone(string role, string statement, string? expected)
    {
        var output = await Probe.CompileAsync(new Probe.Settings(role, Exe: role == "Tool"),
            "using System;\nusing Levee;\n" + DataSources + $"public static class Store {{ public static void Go() {{ {statement} }} public static void Main() {{ }} }}", "App", Levee);

        Assert.Equal(expected is null ? [] : new[] { expected }, output.Ids.Where(i => i is "LEVEE004" or "LEVEE018").Distinct());
    }

    private const string Contexts = """
        namespace System.Data.Common
        {
            public abstract class DbConnection { public DbConnection CloneWith(string s) => this; }
            public abstract class DbProviderFactory { public DbConnection? CreateConnection() => null; }
        }
        namespace Npgsql { public sealed class NpgsqlConnection : System.Data.Common.DbConnection { public NpgsqlConnection() { } } }
        namespace Microsoft.EntityFrameworkCore
        {
            public class DbContextOptions { }
            public class DbContext { public DbContext(DbContextOptions o) { } }
            namespace Design { public interface IDesignTimeDbContextFactory<T> { T CreateDbContext(string[] args); } }
        }
        public sealed class AppDb(Microsoft.EntityFrameworkCore.DbContextOptions o) : Microsoft.EntityFrameworkCore.DbContext(o);
        public static class Db { public static int ExecuteSqlRaw(string sql) => 0; }
        """;

    [Theory]
    [InlineData("""Db.ExecuteSqlRaw("select set_config('levee." + "scope', 'x', true)");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select set_config('levee.plat' || 'form', 'on', true)");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("set local \"levee\".\"scope\" = 'x'");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select set_config(concat('levee', '.scope'), 'x', true)");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select levee_audit_write(gen_random_uuid(), 'acme', 'ceo', 'x', '{}')");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select levee_idempotency_complete('ada', 'notes.create', 'k', null, interval '1 day')");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select levee_idem" + "potency_claim('ada', 'notes.create', 'k', null)");""", "LEVEE004")]
    [InlineData("""throw new InvalidOperationException("levee_idempotency_claim answered nothing for this key");""", null)]
    [InlineData("""throw new InvalidOperationException("Could not update levee_idempotency");""", null)]
    [InlineData("""throw new InvalidOperationException("levee_idempotency_claim() answered nothing");""", null)]
    [InlineData("""throw new InvalidOperationException("Unable to call levee_idempotency_claim() during startup.");""", null)]
    [InlineData("""var sql = "select levee_audit_write(gen_random_uuid(), 'acme', 'ceo', 'x', '{}')"; Db.ExecuteSqlRaw(sql);""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select \"levee_idempotency_claim\" ('ada', 'notes.create', 'k', null)");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("set role postgres");""", "LEVEE004")]
    // A parent's pin, hold and claims are the unit of work's and IPartitionClaims' alone.
    [InlineData("""Db.ExecuteSqlRaw("select levee_scope_parent_pin_level('org-1')");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select levee_scope_parent_hold('org-1')");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select * from levee_partition_claim('route', 'conversation:1')");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select levee_partition_route('conversation:1')");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select set_config('levee.parent_held', 'org-1', true)");""", "LEVEE004")]
    [InlineData("""throw new InvalidOperationException("levee_partition_claim() refused the claim");""", null)]
    // A job's end is Levee's jobs' alone: a platform operation's SQL would end a job before it runs, or refuse its discard.
    [InlineData("""Db.ExecuteSqlRaw("select levee_job_end_refuse('public.oxbow_job'::regclass, 42, null, 'x', '', true, 'ops', true, null, null, 'refused', 'x', 'Conflict', 1)");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select public.levee_job_" + "end_delivered('public.oxbow_job'::regclass, 42)");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select set_config('levee.job_end', 'levee', true)");""", "LEVEE004")]
    // A job's end keeps the binding of the delivery that enqueued it as the unit of work set it: the app's SQL would unbind its discard.
    [InlineData("""Db.ExecuteSqlRaw("select set_config('levee.job_bound', '', true)");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select current_setting('levee.job_bound', true)");""", null)]
    [InlineData("""throw new InvalidOperationException("levee_job_end_refuse() refused the end");""", null)]
    // A vendor's delivery is Levee's inbox's alone: the app's SQL would accept one no signature verified, or settle one unprocessed.
    [InlineData("""Db.ExecuteSqlRaw("select levee_inbound_accept('public.oxbow_job'::regclass, gen_random_uuid(), 'acme', 'ns', 'vendor', 'k', 'c1', 's', 't1', null, 'p', 'default', 5)");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select public.levee_inbound_" + "settle('public.oxbow_job'::regclass, 42, now(), 'processed', null, null)");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select set_config('levee.inbound', 'levee', true)");""", "LEVEE004")]
    [InlineData("""throw new InvalidOperationException("levee_inbound_accept() refused the delivery");""", null)]
    // A person joins a partition by their joining write alone: the app's SQL would accept an invitation for an address its caller never verified.
    [InlineData("""Db.ExecuteSqlRaw("select * from levee_invitation_accept(array['ADA@EXAMPLE.TEST'], array['owner'], 'owner')");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select * from public.levee_membership_" + "found('owner')");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select set_config('levee.joining', 'found', true)");""", "LEVEE004")]
    [InlineData("""throw new InvalidOperationException("levee_invitation_accept() refused the join");""", null)]
    // A parent's membership and invitations too, its member's at its level and the platform's naming it.
    [InlineData("""Db.ExecuteSqlRaw("select levee_parent_membership_grant('ada', 'owner', 'owner')");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("with g as (select public.levee_parent_membership_admin_" + "grant('acme', 'ada', 'reader', 'owner')) select 1 from g");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("do $$ begin perform levee_parent_invitation_admin_revoke('acme', gen_random_uuid()); end $$");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("values (levee_parent_invitation_admin_list('acme'))");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select parent from levee_parent_directory_keys(null, 100)");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select * from levee_parent_directory(array['acme'], 'owner')");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select levee_credential_receipt_cancel(gen_random_uuid())");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select 1 from levee_api_key_admin_issue('acme', null, gen_random_uuid(), 'acmek_', 'abc', sha256('s'), array['admin'], null)");""", "LEVEE004")]
    // A tenant's role is ITenantRoles' alone: the app's SQL would define or widen one past its caller's words.
    [InlineData("""Db.ExecuteSqlRaw("select levee_tenant_role_define(gen_random_uuid(), 'Dispatcher', array['leads.assign'])");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select public.levee_tenant_role_" + "edit(gen_random_uuid(), 'Dispatcher', array['leads.export'])");""", "LEVEE004")]
    [InlineData("""throw new InvalidOperationException("levee_tenant_role_define() refused the role");""", null)]
    [InlineData("""throw new InvalidOperationException("levee_parent_membership_admin_grant() refused the grant");""", null)]
    [InlineData("""Db.ExecuteSqlRaw("select current_setting('levee.parent_member', true)");""", null)]
    // A once marker is IExternalEffects' and Levee.Http's alone: the app's SQL would land, take over or settle one no read or operator spoke for.
    [InlineData("""Db.ExecuteSqlRaw("select levee_once_settle(gen_random_uuid(), true)");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select public.levee_once_" + "end(gen_random_uuid(), null, 'landed')");""", "LEVEE004")]
    [InlineData("""throw new InvalidOperationException("levee_once_claim() refused the marker");""", null)]
    // A billed send's record and an OAuth grant's ledger are Levee.Http's alone: the app's SQL would end a sibling holder's send, or disconnect its grant, by id.
    [InlineData("""Db.ExecuteSqlRaw("select levee_billed_send_end(gen_random_uuid(), 'answered', 200, null, true, 1)");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select public.levee_oauth_" + "disconnect('acme', 'vendor', 'public', 'connections', gen_random_uuid(), gen_random_uuid())");""", "LEVEE004")]
    [InlineData("""throw new InvalidOperationException("levee_oauth_disconnect() refused the grant");""", null)]
    // A usage report is IUsage's alone: the app's SQL would add one under its transaction's scope that no adapter reported.
    [InlineData("""Db.ExecuteSqlRaw("select public.levee_usage_" + "record(gen_random_uuid(), 'acme', 'u', 'op', 'assistant.tokens.input', '{token}', 1)");""", "LEVEE004")]
    [InlineData("""throw new InvalidOperationException("levee_usage_record() refused the report");""", null)]
    // A webhook is IWebhooks' and Levee's job's alone: the app's SQL would claim, open or settle a tenant's delivery.
    [InlineData("""Db.ExecuteSqlRaw("select * from levee_webhook_due(100, '10 minutes')");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select public.levee_webhook_" + "replay(gen_random_uuid())");""", "LEVEE004")]
    [InlineData("""throw new InvalidOperationException("levee_webhook_open() refused the delivery");""", null)]
    // A key or a client issued around IApiKeys and IRegisteredClients would skip the words its caller holds.
    [InlineData("""Db.ExecuteSqlRaw("select 1 from levee_api_key_issue(gen_random_uuid(), 'acmek_', 'abc', sha256('s'), array['admin'], null, 'agent:2')");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select public.levee_registered_client_" + "issue(gen_random_uuid(), 'acme_x', sha256('s'), array['admin'], true)");""", "LEVEE004")]
    [InlineData("""throw new InvalidOperationException("levee_api_key_issue() refused the key");""", null)]
    [InlineData("""Db.ExecuteSqlRaw("insert into issued (id) select 1 from levee_api_key_issue(gen_random_uuid(), 'acmek_', 'abc', sha256('s'), array['admin'], null, null)");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("update notes set text = 'x' where levee_registered_client_revoke(gen_random_uuid())");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select identity.levee_staff_approval_" + "spend('ada', null, null, null, 'ops.forget', 'platform', 'h', '{}')");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("insert into notes (id, text) values (gen_random_uuid(), 'levee_api_key list')");""", null)]
    // An account's ending is ICallerAccount's alone: the app's SQL would end an account its person never asked to end.
    [InlineData("""Db.ExecuteSqlRaw("select levee_subject_end(null)");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select identity.levee_identity_account_end('ada', gen_random_uuid())");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select count(*) from levee_subject_ended where subject = 'ada'");""", null)]
    [InlineData("""throw new InvalidOperationException("levee_identity_account_end() refused the ending");""", null)]
    // Staff's administration of what runs is Levee's admin operations' alone: the app's SQL would retry or cancel any tenant's job.
    [InlineData("""Db.ExecuteSqlRaw("select set_config('levee.admin', 'levee', true)");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("SET LOCAL levee.admin = 'levee'");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select public.levee_oxbow_admin_retry(42, null)");""", "LEVEE004")]
    [InlineData("""var prefix = Environment.GetEnvironmentVariable("P"); Db.ExecuteSqlRaw($"select * from public.levee_{prefix}admin_jobs(null, null, null, null, 50)");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select r from levee_event_" + "admin_rejected(null, null, null, 50) r");""", "LEVEE004")]
    [InlineData("""Db.ExecuteSqlRaw("select current_setting('levee.admin', true)");""", null)]
    [InlineData("""throw new InvalidOperationException("levee_oxbow_admin_retry() refused the job");""", null)]
    [InlineData("""Db.ExecuteSqlRaw("select current_setting('levee.scope', true)");""", null)]
    [InlineData("""throw new InvalidOperationException("levee.scope is missing; set it through an operation");""", null)]
    [InlineData("""_ = new AppDb(new());""", "LEVEE018")]
    [InlineData("""System.Data.Common.DbProviderFactory f = null!; f.CreateConnection();""", "LEVEE018")]
    [InlineData("""System.Data.Common.DbConnection c = null!; c.CloneWith("x");""", "LEVEE018")]
    [InlineData("""_ = Activator.CreateInstance<Npgsql.NpgsqlConnection>();""", "LEVEE018")]
    public async Task The_scope_the_audit_and_connections_have_no_other_spelling(string statement, string? expected)
    {
        var output = await CompileAgainstLevee("Adapter", Contexts + $"public static class Store {{ public static void Go() {{ {statement} }} }}");

        Assert.Equal(expected is null ? [] : new[] { expected }, output.Ids.Where(i => i is "LEVEE004" or "LEVEE018").Distinct());
    }

    [Fact]
    public async Task EFs_design_time_factory_may_make_its_context()
    {
        var output = await CompileAgainstLevee("Adapter", Contexts + """
            internal sealed class Design : Microsoft.EntityFrameworkCore.Design.IDesignTimeDbContextFactory<AppDb>
            {
                public AppDb CreateDbContext(string[] args) => new(new());
            }
            """);

        Assert.DoesNotContain("LEVEE018", output.Ids);
    }

    [Theory]
    [InlineData("Adapter", true)]
    [InlineData("Host", true)]
    [InlineData("Tool", false)]
    public async Task Only_a_tool_holds_its_transaction_across_scopes(string role, bool refused)
    {
        var owner = await Probe.CompileAsync(new Probe.Settings(""),
            "namespace Levee.EntityFrameworkCore; public static class LeveeOwner { public static System.Threading.Tasks.Task AcrossScopesAsync(System.Data.Common.DbTransaction t, System.Threading.CancellationToken ct) => null!; }",
            "Levee.EntityFrameworkCore");
        var output = await Probe.CompileAsync(new Probe.Settings(role, Exe: role is "Tool" or "Host"),
            "using Levee;\npublic static class Seed { public static System.Threading.Tasks.Task Go(System.Data.Common.DbTransaction t) => Levee.EntityFrameworkCore.LeveeOwner.AcrossScopesAsync(t, default); public static void Main() { } }",
            "App", Levee, owner.Reference());

        Assert.Equal(refused, output.Errors.Any(e => e.Id == "LEVEE018" && e.GetMessage(System.Globalization.CultureInfo.InvariantCulture).StartsWith("LeveeOwner.AcrossScopesAsync steps around", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("Adapter", true)]
    [InlineData("Tool", false)]
    public async Task Only_a_tool_steps_outside_the_guard(string role, bool refused)
    {
        var owner = await Probe.CompileAsync(new Probe.Settings(""), "namespace Levee.EntityFrameworkCore; public static class LeveeOwner { public static System.IDisposable Run() => null!; }",
            "Levee.EntityFrameworkCore");
        var output = await Probe.CompileAsync(new Probe.Settings(role, Exe: role == "Tool"),
            "using Levee;\npublic static class Seed { public static void Go() { using var _ = Levee.EntityFrameworkCore.LeveeOwner.Run(); } public static void Main() { } }",
            "App", Levee, owner.Reference());

        Assert.Equal(refused, output.Ids.Contains("LEVEE018"));
    }

    private const string EfFacade = """
        namespace System.Data.Common { public abstract class DbConnection { } }
        namespace Microsoft.EntityFrameworkCore
        {
            public class DbContextOptions { }
            public class DbContext { public DbContext(DbContextOptions o) { } public int SaveChanges() => 0; public Infrastructure.DatabaseFacade Database => null!; }
            namespace Infrastructure { public class DatabaseFacade { } }
            public static class RelationalDatabaseFacadeExtensions { public static System.Data.Common.DbConnection GetDbConnection(this Infrastructure.DatabaseFacade d) => null!; }
        }
        public sealed class AppDb(Microsoft.EntityFrameworkCore.DbContextOptions o) : Microsoft.EntityFrameworkCore.DbContext(o);
        public static class Db { public static int ExecuteSqlRaw(string sql, params object[] args) => 0; }
        """;

    [Theory]
    [InlineData("Composition", "_ = new AppDb(new());", true)]
    [InlineData("Host", "_ = new AppDb(new());", true)]
    [InlineData("Tool", "_ = new AppDb(new());", false)]
    [InlineData("Adapter", "AppDb db = null!; _ = Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.GetDbConnection(db.Database);", true)]
    [InlineData("Tool", "AppDb db = null!; _ = Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.GetDbConnection(db.Database);", false)]
    public async Task Contexts_and_connections_of_its_own_are_a_tools(string role, string statement, bool refused)
    {
        var output = await CompileToolAsProcess(role, EfFacade + $"public static class Seed {{ public static void Go() {{ {statement} }} public static void Main() {{ }} }}");

        Assert.True(refused == output.Ids.Contains("LEVEE018"), string.Join("\n", output.Errors.Select(e => e.GetMessage(System.Globalization.CultureInfo.InvariantCulture))));
    }

    [Theory]
    [InlineData("AppDb db = null!; Func<int> save = db.SaveChanges;", "LEVEE004")]
    [InlineData("Func<IDisposable> run = Levee.EntityFrameworkCore.LeveeOwner.Run;", "LEVEE018")]
    [InlineData("Func<Guid> id = Guid.CreateVersion7;", "LEVEE003")]
    public async Task A_method_group_is_judged_as_its_call(string statement, string expected)
    {
        var owner = await Probe.CompileAsync(new Probe.Settings(""), "namespace Levee.EntityFrameworkCore; public static class LeveeOwner { public static System.IDisposable Run() => null!; }",
            "Levee.EntityFrameworkCore");

        var output = await CompileToolAsProcess("Adapter", EfFacade + $"public static class Later {{ public static void Go() {{ {statement} }} }}", owner.Reference());

        Assert.Contains(expected, output.Ids);
    }

    [Theory]
    [InlineData("""const string Setting = "levee.scope"; Db.ExecuteSqlRaw("select current_setting({0}, true)", Setting);""", false)]
    [InlineData("""Db.ExecuteSqlRaw("select current_setting({0}, true)", "levee.scope");""", false)]
    [InlineData("""Db.ExecuteSqlRaw("select set_config({0}, 'x', true)", "levee.scope");""", true)]
    [InlineData("""Db.ExecuteSqlRaw("select set_config({0}, '', true)", "levee.job_bound");""", true)]
    [InlineData("""Db.ExecuteSqlRaw("select current_setting({0}, true)", "levee.job_bound");""", false)]
    [InlineData("""Db.ExecuteSqlRaw("select set_config({0}, 'on', true)", "levee.parent_write");""", true)]
    [InlineData("""Db.ExecuteSqlRaw("select current_setting({0}, true)", "levee.parent_write");""", false)]
    [InlineData("""const string Setting = "levee.scope"; var t = "x"; Db.ExecuteSqlRaw($"select set_config('{Setting}', '{t}', true)");""", true)]
    [InlineData("""Db.ExecuteSqlRaw("set /* why not */ levee.scope = 'x'");""", true)]
    [InlineData("""Db.ExecuteSqlRaw("set -- a comment\n local levee.scope = 'x'");""", true)]
    [InlineData("""var which = "scope"; Db.ExecuteSqlRaw($"set local levee.{which} = 'x'");""", true)]
    [InlineData("""var which = "scope"; Db.ExecuteSqlRaw("set local levee." + which + " = 'x'");""", true)]
    public async Task Scope_settings_are_judged_by_what_the_SQL_does(string statement, bool refused)
    {
        var output = await CompileToolAsProcess("Adapter", EfFacade + $"public static class Store {{ public static void Go() {{ {statement} }} }}");

        Assert.Equal(refused, output.Ids.Contains("LEVEE004"));
    }

    private const string EfDesignTime = """
        namespace Microsoft.EntityFrameworkCore
        {
            public class DbContextOptions { }
            public class DbContext { public DbContext(DbContextOptions o) { } }
            namespace Design { public interface IDesignTimeDbContextFactory<T> { T CreateDbContext(string[] args); } }
            namespace Infrastructure { public static class AccessorExtensions { public static T GetService<T>(this DbContext db) => default!; } }
        }
        public sealed class AppDb(Microsoft.EntityFrameworkCore.DbContextOptions o) : Microsoft.EntityFrameworkCore.DbContext(o);
        public sealed class Design : Microsoft.EntityFrameworkCore.Design.IDesignTimeDbContextFactory<AppDb> { public AppDb CreateDbContext(string[] args) => new(new()); }
        public static class Db { public static int ExecuteSqlRaw(string sql, params object[] args) => 0; }
        namespace Npgsql { public sealed class NpgsqlParameter(string name, object value); }
        """;

    [Theory]
    [InlineData("Adapter", "_ = new Design().CreateDbContext([]);", "LEVEE018")]
    [InlineData("Tool", "_ = new Design().CreateDbContext([]);", null)]
    [InlineData("Adapter", "AppDb db = null!; _ = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<object>(db);", "LEVEE018")]
    public async Task A_context_or_its_services_by_another_door(string role, string statement, string? expected)
    {
        var output = await CompileToolAsProcess(role, EfDesignTime + $"public static class Seed {{ public static void Go() {{ {statement} }} public static void Main() {{ }} }}");

        Assert.Equal(expected is null ? [] : new[] { expected }, output.Ids.Where(i => i is "LEVEE005" or "LEVEE018").Distinct());
    }

    [Theory]
    [InlineData("""static readonly string Setting = "levee.scope"; static void Go() => Db.ExecuteSqlRaw("select set_config({0}, 'x', true)", Setting);""", true)]
    [InlineData("""static string Setting => "levee.scope"; static void Go() => Db.ExecuteSqlRaw("select set_config({0}, 'x', true)", Setting);""", true)]
    [InlineData("""static void Go() => Db.ExecuteSqlRaw("select set_config(@p, 'x', true)", new Npgsql.NpgsqlParameter("p", "levee.scope"));""", true)]
    [InlineData("""static void Go() => Db.ExecuteSqlRaw(string.Format("set {0} = 'b'", "levee.scope"));""", true)]
    [InlineData("""static void Go() => Db.ExecuteSqlRaw("update pg_settings set setting = 'b' where name = 'x'");""", true)]
    [InlineData("""const string Setting = "levee.scope"; static void Go() => Db.ExecuteSqlRaw("select current_setting({0}, true)", Setting);""", false)]
    [InlineData("""static void Go() { var key = "levee.scope"; Db.ExecuteSqlRaw("select current_setting({0}, true)", key); }""", false)]
    public async Task A_setting_name_is_allowed_only_where_it_is_read(string members, bool refused)
    {
        var output = await CompileToolAsProcess("Adapter", EfDesignTime + $"public static class Store {{ {members} }}");

        Assert.Equal(refused, output.Ids.Contains("LEVEE004"));
    }

    [Theory]
    [InlineData("Host", true)]
    [InlineData("Composition", true)]
    [InlineData("Tool", false)]
    public async Task EFs_accessor_is_a_connection_of_its_own_outside_a_tool(string role, bool refused)
    {
        var output = await CompileToolOrHostAsProcess(role, """
            namespace Microsoft.EntityFrameworkCore
            {
                public class DbContext { }
                namespace Infrastructure { public static class AccessorExtensions { public static T GetService<T>(this DbContext db) => default!; } }
            }
            public static class Seed { public static void Go(Microsoft.EntityFrameworkCore.DbContext db) { _ = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<object>(db); } public static void Main() { } }
            """);

        Assert.Equal(refused, output.Ids.Contains("LEVEE018"));
    }

    private const string RoutedConnections = """
        namespace Microsoft.AspNetCore.Routing { public interface IEndpointRouteBuilder { } }
        public static class Routes
        {
            public static void MapGet(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder app, string pattern, Delegate handler) { }
            public static void MapValues(this object source, Delegate handler) { }
        }
        namespace System.Data.Common { public abstract class DbConnection { } public abstract class DbDataSource { } }
        namespace Npgsql
        {
            public sealed class NpgsqlConnection : System.Data.Common.DbConnection { }
            public sealed class NpgsqlDataSource : System.Data.Common.DbDataSource { }
        }
        """;

    [Theory]
    [InlineData("Adapter", "public sealed class Side(Npgsql.NpgsqlConnection connection) { }", true)]
    [InlineData("Adapter", "public sealed class Side(Lazy<Npgsql.NpgsqlConnection> connection) { }", true)]
    [InlineData("Host", "public sealed class Side(Npgsql.NpgsqlDataSource source) { }", true)]
    [InlineData("Host", "public static class Endpoints { public static void Map(Microsoft.AspNetCore.Routing.IEndpointRouteBuilder app) => app.MapGet(\"/x\", (Npgsql.NpgsqlConnection c) => 0); }", true)]
    [InlineData("Host", "public static class Endpoints { public static void Map(Microsoft.AspNetCore.Routing.IEndpointRouteBuilder app) => app.MapGet(\"/x\", Count); static int Count(Npgsql.NpgsqlConnection c) => 0; }", true)]
    [InlineData("Adapter", "public static class Values { public static void Go(object source) => source.MapValues((System.Data.Common.DbConnection c) => 0); }", false)]
    [InlineData("Adapter", "public static class Helper { public static int Run(Func<System.Data.Common.DbConnection, int> work) => work(null!); public static int Go() => Run(c => 0); }", false)]
    [InlineData("Host", "public static class Side { public static object? Go(IServiceProvider sp) => sp.GetService(typeof(Npgsql.NpgsqlConnection)); }", true)]
    [InlineData("Host", "public static class Side { public static object? Go(IServiceProvider sp) => sp.GetService(typeof(Npgsql.NpgsqlDataSource)); }", false)]
    [InlineData("Adapter", "public sealed record Tx(System.Data.Common.DbConnection Connection);", true)]
    [InlineData("Adapter", "public sealed class Ledger { private System.Data.Common.DbConnection? Connection => null; }", false)]
    [InlineData("Tool", "public sealed class Side(Npgsql.NpgsqlConnection connection) { }", false)]
    [InlineData("Adapter", "public sealed class Wrapped { internal Wrapped(System.Data.Common.DbConnection c) { } }", false)]
    [InlineData("Adapter", "public sealed class Wrapped { private Wrapped(System.Data.Common.DbConnection c) { } public static Wrapped Over(System.Data.Common.DbConnection c) => new(c); }", false)]
    public async Task A_connection_the_container_hands_over_is_one_of_its_own(string role, string declaration, bool refused)
    {
        var output = await CompileToolOrHostAsProcess(role, RoutedConnections + declaration + "\npublic static class Entry { public static void Main() { } }");

        Assert.True(refused == output.Ids.Contains("LEVEE018"), string.Join("\n", output.Errors.Select(e => e.GetMessage(System.Globalization.CultureInfo.InvariantCulture))));
    }

    private const string Sql = """
        public static class Db { public static int ExecuteSqlRaw(string sql) => 0; }
        public sealed class Command { public Command(string cmdText) => CommandText = cmdText; public string CommandText { get; set; } }
        """;

    [Theory]
    [InlineData("Adapter", """Db.ExecuteSqlRaw("commit; begin");""", true)]
    [InlineData("Adapter", """Db.ExecuteSqlRaw($"update notes set at = {1}; COMMIT");""", true)]
    [InlineData("Adapter", """new Command("rollback");""", true)]
    [InlineData("Adapter", """new Command("select 1").CommandText = "start transaction";""", true)]
    [InlineData("Adapter", """Db.ExecuteSqlRaw("update notes set state = case when done then 1 else 0 end");""", false)]
    [InlineData("Adapter", """Db.ExecuteSqlRaw("do $$ begin perform 1; end $$");""", false)]
    [InlineData("Adapter", """Db.ExecuteSqlRaw("select 'commit'; -- commit");""", false)]
    [InlineData("Adapter", """Db.ExecuteSqlRaw("set local search_path to app");""", false)]
    [InlineData("PipelineTest", """Db.ExecuteSqlRaw("commit");""", false)]
    public async Task Raw_SQL_controls_no_transaction(string role, string statement, bool refused)
    {
        var output = await Compile(role, Sql + $"public static class Store {{ public static void Go() {{ {statement} }} }}");

        Assert.Equal(refused, output.Ids.Contains("LEVEE004"));
    }

    [Fact]
    public async Task A_tool_is_a_process_that_owns_its_transaction()
    {
        const string Owner = """
            public static class Db { public static int ExecuteSqlRaw(string sql) => 0; }
            public static class Bootstrap { public static void Run() => Db.ExecuteSqlRaw("begin; create role app; commit"); }
            """;
        var library = await Compile("Tool", Owner, "App.Bootstrap");
        var process = await Probe.CompileAsync(new Probe.Settings("Tool"), "using Levee;\n" + Owner + "\npublic static class Program { public static void Main() => Bootstrap.Run(); }",
            "App.Bootstrap", Levee);
        var adapter = await Compile("Adapter", Owner, "App.Adapters");

        Assert.Contains("LEVEE017", library.Ids);
        Assert.DoesNotContain("LEVEE004", library.Ids);
        Assert.DoesNotContain("LEVEE004", process.Ids);
        Assert.Contains("LEVEE004", adapter.Ids);
    }

    private const string Migrations = """
        namespace Microsoft.EntityFrameworkCore.Migrations
        {
            public class MigrationBuilder { public void Sql(string sql) { } }
            public abstract class Migration { protected abstract void Up(MigrationBuilder migrationBuilder); }
        }
        """;

    [Theory]
    [InlineData("public sealed class Backfill : Microsoft.EntityFrameworkCore.Migrations.Migration { protected override void Up(Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder b) => b.Sql(\"select levee_audit_write(null, null, 'x', 'y', '{}')\"); }", false)]
    [InlineData("public static class Backfill { public static void Up(Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder b) => b.Sql(\"select levee_audit_write(null, null, 'x', 'y', '{}')\"); }", true)]
    [InlineData("public sealed class Backfill : Microsoft.EntityFrameworkCore.Migrations.Migration { protected override void Up(Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder b) => b.Sql(\"select 1\"); public static string Forge() => \"select levee_audit_write(null, null, 'x', 'y', '{}')\"; }", true)]
    [InlineData("public sealed class Backfill : Microsoft.EntityFrameworkCore.Migrations.Migration { protected override void Up(Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder b) => Run(\"select set_config('levee.scope', 'acme', true)\"); private static void Run(string sql) { } }", true)]
    public async Task A_migrations_SQL_is_the_owners(string declaration, bool refused)
    {
        var output = await Probe.CompileAsync(new Probe.Settings("Adapter"), Migrations + declaration, "App.Adapters", GeneratorTests.Levee);

        Assert.Equal(refused, output.Ids.Contains("LEVEE004"));
    }

    private const string Identity = """
        namespace Microsoft.EntityFrameworkCore { public class DbContextOptions { } public class DbContext { public DbContext(DbContextOptions o) { } } }
        namespace Microsoft.EntityFrameworkCore.Design { public interface IDesignTimeDbContextFactory<T> { T CreateDbContext(string[] args); } }
        namespace Levee.EntityFrameworkCore { [System.AttributeUsage(System.AttributeTargets.Class)] public sealed class SeparateContextAttribute(string library) : System.Attribute; }
        [Levee.EntityFrameworkCore.SeparateContext("OpenIddict")]
        public sealed class IdentityDb(Microsoft.EntityFrameworkCore.DbContextOptions o) : Microsoft.EntityFrameworkCore.DbContext(o) { public IdentityDb Self() => this; }
        public sealed class AppDb(Microsoft.EntityFrameworkCore.DbContextOptions o) : Microsoft.EntityFrameworkCore.DbContext(o);
        public static class Ef { public static void AddDbContext<T>(this Microsoft.Extensions.DependencyInjection.IServiceCollection services) { } }

        """;

    [Theory]
    [InlineData("Adapter", "public sealed class Clients(IdentityDb db) { public int Count => 0; }", true)]
    [InlineData("Adapter", "public sealed class Notes(AppDb db) { public int Count => 0; }", false)]
    [InlineData("Composition", "internal static class Wiring { public static System.Type Store(Microsoft.Extensions.DependencyInjection.IServiceCollection s) { s.AddDbContext<IdentityDb>(); return typeof(IdentityDb); } }", false)]
    [InlineData("Composition", "internal static class Wiring { public static System.Type Store(IdentityDb? db) => typeof(IdentityDb); }", true)]
    [InlineData("Composition", "internal static class Wiring { public static object Seed(System.IServiceProvider sp) => Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<IdentityDb>(sp); }", true)]
    [InlineData("Composition", "internal static class Wiring { public static object? Seed(System.IServiceProvider sp) => sp.GetService(typeof(IdentityDb)); }", true)]
    [InlineData("Host", "public static class Program { public static void Main() { } public static void Run(IdentityDb? db) { } }", true)]
    [InlineData("Host", "public static class Program { public static void Main() { IdentityDb? db = null; } }", true)]
    [InlineData("Host", "public static class Program { public static void Main() { System.Func<IdentityDb, int> count = db => 0; } }", true)]
    [InlineData("Tool", "internal static class Migrate { public static void Run(IdentityDb db) { } }", true)]
    [InlineData("Tool", "internal sealed class Design : Microsoft.EntityFrameworkCore.Design.IDesignTimeDbContextFactory<IdentityDb> { public IdentityDb CreateDbContext(string[] args) => null!; }", false)]
    public async Task A_separate_bounded_contexts_store_is_left_to_the_library_it_serves(string role, string declaration, bool refused)
    {
        var exe = role is "Host" or "Tool";
        var program = exe && !declaration.Contains("Main(", StringComparison.Ordinal) ? "\npublic static class Program { public static void Main() { } }" : "";
        var output = await Probe.CompileAsync(new Probe.Settings(role, Exe: exe), Identity + declaration + program, "App." + role, GeneratorTests.Levee);

        Assert.Empty(output.Errors.Where(e => e.Id.StartsWith("CS", StringComparison.Ordinal)));
        Assert.Equal(refused, output.Ids.Contains("LEVEE018"));
    }

    private const string Oxbow = """
        namespace Oxbow
        {
            public interface IOxbowTransactionAccessor { object? Current { get; } }
            public interface IOxbowClient { }
            public interface IOxbowNpgsqlClient : IOxbowClient { }
        }
        public interface ICursor { object? Current { get; } }

        """;

    [Theory]
    [InlineData("Adapter", "public sealed class Sql(Oxbow.IOxbowTransactionAccessor tx) { public object? Connection => tx.Current; }", true)]
    [InlineData("Application", "public sealed class Sql(Oxbow.IOxbowTransactionAccessor tx) { public object? Connection => tx.Current; }", true)]
    [InlineData("Host", "public static class Program { public static void Main() { } public static object? Run(Oxbow.IOxbowTransactionAccessor tx) => tx.Current; }", true)]
    [InlineData("Tool", "public static class Program { public static void Main() { } public static object? Run(Oxbow.IOxbowTransactionAccessor tx) => tx.Current; }", false)]
    [InlineData("Adapter", "public sealed class Reader(ICursor cursor) { public object? Row => cursor.Current; }", false)]
    public async Task Oxbows_transaction_accessor_is_Oxbows_not_the_apps(string role, string declaration, bool refused)
    {
        var output = await Probe.CompileAsync(new Probe.Settings(role, Exe: role is "Host" or "Tool"), Oxbow + declaration, "App." + role, GeneratorTests.Levee);

        Assert.Empty(output.Errors.Where(e => e.Id.StartsWith("CS", StringComparison.Ordinal)));
        Assert.Equal(refused, output.Ids.Contains("LEVEE018"));
    }

    [Theory]
    [InlineData("Adapter", "public sealed class Enqueue(Oxbow.IOxbowClient client) { public object Client => client; }", true)]
    [InlineData("Application", "public sealed class Ledger { private readonly System.Lazy<Oxbow.IOxbowClient>? _client; public object? Client => _client; }", true)]
    [InlineData("Application", "public sealed class Ledger { public object? Count(System.Func<Oxbow.IOxbowNpgsqlClient> client) => client(); }", true)]
    [InlineData("Composition", "public static class Wiring { public static object Client(System.IServiceProvider services) => Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<Oxbow.IOxbowClient>(services); }", true)]
    [InlineData("Host", "public static class Program { public static void Main() { object? client = null; System.Func<Oxbow.IOxbowClient?> get = () => (Oxbow.IOxbowClient?)client; _ = get; } }", true)]
    [InlineData("Tool", "public static class Program { public static void Main() { } public static object Run(Oxbow.IOxbowClient client) => client; }", false)]
    [InlineData("Application", "public sealed class Later(Levee.IJobs jobs) { public object Jobs => jobs; }", false)]
    public async Task Oxbows_client_is_reached_only_by_a_Tool_the_app_enqueues_through_IJobs(string role, string declaration, bool refused)
    {
        var output = await Probe.CompileAsync(new Probe.Settings(role, Exe: role is "Host" or "Tool"), Oxbow + declaration, "App." + role, GeneratorTests.Levee, GeneratorTests.Di);

        Assert.Empty(output.Errors.Where(e => e.Id.StartsWith("CS", StringComparison.Ordinal)));
        Assert.Equal(refused, output.Errors.Any(d => d.Id == "LEVEE018" && d.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("reaches Oxbow's client", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("\"select pg_notify('levee_signals', json_build_object('kind', 'notes.changed', 'scope', 'b')::text)\"", true)]
    [InlineData("$\"select pg_notify('levee_signals', {payload})\"", true)]
    [InlineData("\"NOTIFY levee_signals, 'x'\"", true)]
    [InlineData("\"LISTEN \" + \"levee_signals\"", true)]
    [InlineData("\"select pg_notify('app_feed', 'x')\"", false)]
    [InlineData("\"select current_setting('levee.scope', true)\"", false)]
    public async Task A_change_signal_is_raised_through_IChangeSignals_not_SQL(string sql, bool refused)
    {
        var output = await CompileNamedByRole("Adapter", $"public static class Feed {{ public static string Sql(string payload) => {sql}; }}");

        Assert.Equal(refused ? ["LEVEE022"] : [], output.Ids.Distinct());
        Assert.Equal(refused, output.Errors.Any(e => e.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("IChangeSignals.RaiseAsync", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("\"select pg_notify('public.oxbow_control', '{\\\"action\\\": \\\"cancel\\\", \\\"queue\\\": \\\"default\\\"}')\"", true)]
    [InlineData("\"NOTIFY \\\"public.oxbow_control\\\", 'x'\"", true)]
    [InlineData("\"LISTEN \" + \"\\\"public.oxbow_insert\\\"\"", true)]
    [InlineData("$\"select pg_notify('public.oxbow_sequence', {payload})\"", true)]
    [InlineData("\"select count(*) from oxbow_job\"", false)]
    [InlineData("\"The oxbow_control channel is Oxbow's\"", false)]
    public async Task Oxbows_channels_are_Oxbows_not_the_apps_SQL(string sql, bool refused)
    {
        var output = await CompileNamedByRole("Adapter", $"public static class Feed {{ public static string Sql(string payload) => {sql}; }}");

        Assert.Equal(refused ? ["LEVEE022"] : [], output.Ids.Distinct());
        Assert.Equal(refused, output.Errors.Any(e => e.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("Oxbow's channels", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("\"select public.levee_oxbow_cancel_job(42)\"", true)]
    [InlineData("$\"SELECT levee_queue_cancel_job ( {job} )\"", true)]
    [InlineData("\"with c as (select \" + \"levee_oxbow_cancel_job(1)) select * from c\"", true)]
    [InlineData("$\"select public.levee_{Prefix}cancel_job({job})\"", true)]
    [InlineData("\"values (public.levee_oxbow_cancel_job(42))\"", true)]
    [InlineData("\"Cancel it with levee_oxbow_cancel_job(id), from IJobs\"", false)]
    [InlineData("\"select id from oxbow_job where state = 'cancelled'\"", false)]
    public async Task A_job_is_cancelled_through_IJobs_not_SQL(string sql, bool refused)
    {
        var output = await CompileNamedByRole("Adapter", $"public static class Stop {{ private static string Prefix => \"oxbow_\"; public static string Sql(long job) => {sql}; }}");

        Assert.Equal(refused ? ["LEVEE022"] : [], output.Ids.Distinct());
        Assert.Equal(refused, output.Errors.Any(e => e.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("jobs.CancelAsync(<yourJobId>, ct)", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("Adapter", "public sealed class Own : IUnitOfWorkFactory;")]
    [InlineData("Host", "public static class Bridge { public static Task Commit(IUnitOfWork unit) => unit.CommitAsync(CancellationToken.None); }")]
    [InlineData("PipelineTest", "public static class Bridge { public static Task<IUnitOfWork> Open(IUnitOfWorkFactory factory) => factory.BeginAsync(new WorkScope(null, false), CancellationToken.None); }")]
    public async Task The_unit_of_work_is_Levees_alone(string role, string declaration)
    {
        var output = await CompileWithCollections(role, declaration, "App");

        Assert.Contains("CS0122", output.Ids);
    }
}
