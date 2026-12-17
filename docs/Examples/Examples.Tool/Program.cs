using Examples.Composition;
using Examples.Tool;
using Levee;
using Levee.Generated;
using Levee.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

// begin-snippet: tool-owner
// The Tool's host gives it the configuration and the environment: the owner's login (Postgres:Logins:owner), verified TLS
// outside Development, as every process's data source is. Its content root is beside its build, where its appsettings files
// are copied, so they're read wherever it runs from.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args, ContentRootPath = AppContext.BaseDirectory });
await using var owner = LeveeDataSource.Create(builder.Configuration, builder.Environment, "owner");
// end-snippet

// begin-snippet: tool-settings
// The roles it makes and grants, by the names the Hosts connect as (Postgres:Logins:<login>:Username, dev's defaults where
// none is set), and the clients it registers at the identity provider, each its id and secret from the Tool's settings.
var app = builder.Configuration["Postgres:Logins:app:Username"] ?? "app";
var jobs = builder.Configuration["Postgres:Logins:jobs:Username"] ?? "jobs";
var identity = builder.Configuration["Postgres:Logins:identity:Username"] ?? "identity";
// The drains' roles the Hosts' own options declare, read from the same declaration: a login merely in the settings grants nothing.
var plan = LeveeOwnerPlan.Of(LeveeComposition.Modules, o => o.Examples(new ServiceCollection(), builder.Configuration, builder.Environment));
string[] drains = [.. plan.DrainLogins.Select(login => builder.Configuration[$"Postgres:Logins:{login}:Username"] ?? login)];
// A web's redirects are its URL's: dev gives the Tool Levee:Webs:Site once it knows it, so a later run registers it, and a
// deploy sets the same key.
var web = builder.Configuration["Identity:Web:ClientId"] is { Length: > 0 } id && builder.Configuration["Levee:Webs:Site"] is { Length: > 0 } site
    ? new WebClient(id, builder.Configuration["Identity:Web:Secret"]!, new Uri($"{site.TrimEnd('/')}/signin-oidc"), new Uri($"{site.TrimEnd('/')}/signout-callback-oidc"))
    : null;
var platform = builder.Configuration["Identity:Platform:ClientId"] is { Length: > 0 } platformId
    ? new PlatformClient(platformId, builder.Configuration["Identity:Platform:Secret"]!)
    : null;
// A release task runs to its end, or fails the rollout with its exception.
await OwnerWork.RunAsync(owner, app, jobs, identity, drains, web, platform, args, CancellationToken.None);
// end-snippet
