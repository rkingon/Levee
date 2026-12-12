using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>
/// An app's or a module's <see cref="IStartCheck"/> refuses the start as Levee's own checks do: after the gates, in the same
/// refusal, each problem what's wrong then <c>Fix:</c>, and each check made once.
/// </summary>
public sealed class StartCheckTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Levees(string problem, bool gates = false) : ILeveeStartCheck
    {
        public bool Gates => gates;

        public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>>(problem.Length == 0 ? [] : [problem]);
    }

    private sealed class Made
    {
        public int Built;
        public int Ran;
        public int Disposed;
    }

    private abstract class Counted : IStartCheck, IDisposable
    {
        private readonly Made _made;

        protected Counted(Made made)
        {
            _made = made;
            Interlocked.Increment(ref made.Built);
        }

        protected abstract IReadOnlyList<StartProblem> Problems { get; }

        public Task<IReadOnlyList<StartProblem>> ProblemsAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref _made.Ran);
            return Task.FromResult(Problems);
        }

        public void Dispose() => Interlocked.Increment(ref _made.Disposed);
    }

    private sealed class Missing(Made made) : Counted(made)
    {
        protected override IReadOnlyList<StartProblem> Problems =>
            [new("The billing part is composed without its ledger.", "services.AddBillingLedger() in the Composition.")];
    }

    private sealed class Holds(Made made) : Counted(made)
    {
        protected override IReadOnlyList<StartProblem> Problems => [];
    }

    private static ServiceProvider Services(Made made, ILeveeStartCheck levees, params Type[] checks)
    {
        var services = new ServiceCollection().AddSingleton(made);
        StartChecks.Add(services, levees);
        foreach (var check in checks)
        {
            services.AddScoped(typeof(IStartCheck), check);
        }
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task An_apps_problem_refuses_the_start_beside_Levees_own_each_what_s_wrong_then_its_fix()
    {
        var made = new Made();
        await using var services = Services(made, new Levees("Levee's own is wrong. Fix: what Levee says."), typeof(Missing), typeof(Holds));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartChecks.RunAsync(services, Ct));

        Assert.Equal("Levee's own is wrong. Fix: what Levee says. The billing part is composed without its ledger. Fix: services.AddBillingLedger() in the Composition.",
            refused.Message);
        // One scope for the app's checks, resolved once: each made, run and disposed once.
        Assert.Equal((2, 2, 2), (made.Built, made.Ran, made.Disposed));
    }

    [Fact]
    public async Task An_apps_check_that_finds_nothing_lets_the_start_go_on()
    {
        var made = new Made();
        await using var services = Services(made, new Levees(""), typeof(Holds));

        await StartChecks.RunAsync(services, Ct);

        Assert.Equal((1, 1, 1), (made.Built, made.Ran, made.Disposed));
    }

    [Fact]
    public async Task A_gate_that_refuses_makes_no_app_check()
    {
        var made = new Made();
        await using var services = Services(made, new Levees("The connection isn't verified. Fix: verified TLS.", gates: true), typeof(Missing));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartChecks.RunAsync(services, Ct));

        Assert.Equal("The connection isn't verified. Fix: verified TLS.", refused.Message);
        Assert.Equal(0, made.Built);
    }

    [Theory]
    [InlineData("", "services.AddBillingLedger().")]
    [InlineData(" ", "services.AddBillingLedger().")]
    [InlineData("The ledger is missing.", "")]
    [InlineData("The ledger is missing.", " ")]
    public void A_problem_without_what_s_wrong_or_without_its_fix_cant_be_made(string wrong, string fix)
    {
        Assert.Throws<ArgumentException>(() => new StartProblem(wrong, fix));
    }

    [Fact]
    public void A_problem_is_said_as_what_s_wrong_then_Fix_and_what_to_write()
    {
        Assert.Equal("The ledger is missing. Fix: services.AddBillingLedger().", new StartProblem(" The ledger is missing. ", "services.AddBillingLedger(). ").ToString());
    }
}
