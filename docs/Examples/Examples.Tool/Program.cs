using Examples.Tool;
using Levee.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

// begin-snippet: tool-owner
// The Tool's host gives it the configuration and the environment: the owner's login (Postgres:Logins:owner), verified TLS
// outside Development, as every process's data source is. Its content root is beside its build, where its appsettings files
// are copied, so they're read wherever it runs from.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args, ContentRootPath = AppContext.BaseDirectory });
await using var owner = LeveeDataSource.Create(builder.Configuration, builder.Environment, "owner");
// end-snippet
// The web's URL is Levee:Webs:Site, which dotnet levee dev gives the Tool; until dev has run the web, it's registered on a later run.
var web = builder.Configuration["Identity:Web:ClientId"] is { Length: > 0 } id && builder.Configuration["Levee:Webs:Site"] is { Length: > 0 } site
    ? new WebClient(id, builder.Configuration["Identity:Web:Secret"]!, new Uri($"{site.TrimEnd('/')}/signin-oidc"), new Uri($"{site.TrimEnd('/')}/signout-callback-oidc"))
    : null;
await OwnerWork.RunAsync(owner, builder.Configuration["Postgres:Logins:app:Username"] ?? "app", builder.Configuration["Postgres:Logins:jobs:Username"] ?? "jobs",
    builder.Configuration["Postgres:Logins:identity:Username"] ?? "identity", web, args, CancellationToken.None);
