// fires: LEVEE121
// role: Contracts
using Levee;

namespace Examples.Wrong.Levee121;

public sealed record TenantView(string Key, string Name);

// begin-snippet: levee121-wrong
[Operation("tenants.list", "platform-admin", Summary = "Every tenant.", Platform = true)]
[Cached(Seconds = 300)]
public sealed record ListTenants : IOperation<IReadOnlyList<TenantView>>;
// end-snippet
