// fires: LEVEE144
// role: Application
using Levee;

namespace Examples.Wrong.Levee144;

[Port(RunsLong = true)]
public interface IMachines
{
    Task<Result<Machine>> StartAsync(string image, CancellationToken ct);
}

public sealed record Machine(string Id, [property: Secret] string AccessToken);

internal sealed record MachineDue(string Image);

internal sealed class StartMachine : IProcess<MachineDue>
{
    public async Task RunAsync(MachineDue due, ProcessContext context, CancellationToken ct)
    {
        // begin-snippet: levee144-wrong
        // Wrong: the machine's access token kept as the step's result, read back by every later run.
        var started = await context.LongStepAsync<IMachines, Machine>("start", (machines, t) => machines.StartAsync(due.Image, t), ct);
        // end-snippet
        _ = started;
    }
}
