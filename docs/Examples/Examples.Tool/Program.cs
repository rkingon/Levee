using Examples.Tool;
using Levee.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

// begin-snippet: tool-owner
// The Tool's host gives it the configuration and the environment: the owner's login (Postgres:Logins:owner), verified TLS
// outside Development, as every process's data source is.
var builder = Host.CreateApplicationBuilder(args);
await using var owner = LeveeDataSource.Create(builder.Configuration, builder.Environment, "owner");
// end-snippet
await OwnerWork.RunAsync(owner, builder.Configuration["Roles:App"] ?? "app", builder.Configuration["Roles:Jobs"] ?? "jobs", args, CancellationToken.None);
