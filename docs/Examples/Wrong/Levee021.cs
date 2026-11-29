// fires: LEVEE021
// role: Application
using Examples.Contracts;
using Levee;

namespace Examples.Wrong.Levee021;

internal sealed class TenantDirectory(Dispatcher dispatcher)
{
    // begin-snippet: levee021-wrong
    public Task<Result<IReadOnlyList<TenantView>>> EveryTenantAsync(CancellationToken ct) =>
        dispatcher.SendAsync(new ListTenants(), new SystemPrincipal("directory"), ct); // runs at platform scope, whoever asked
    // end-snippet
}
