using Examples.Adapters;
using Examples.Host;
using Levee;
using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Oxbow;

var builder = WebApplication.CreateBuilder(args);
var postgres = builder.Configuration.GetConnectionString("Postgres")
    ?? throw new InvalidOperationException("ConnectionStrings:Postgres is required: the app's role, which owns nothing and doesn't bypass row-level security.");
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres));
builder.Services.AddDbContext<AppDbContext>((services, options) => options.UseNpgsql(services.GetRequiredService<NpgsqlDataSource>()));

// begin-snippet: host
builder.Services.AddLeveeOperations(builder.Configuration); // generated: the catalog, the dispatcher, every handler and adapter, ports bound
builder.Services.AddLeveePostgres<AppDbContext>();          // the unit of work
builder.Services.AddLeveeOxbow(o => o.Queues["default"] = new QueueOptions { MaxWorkers = 10 }) // Oxbow in the operation's transaction;
    .AddLeveeJobs();                                        // IJobs on top. A process that works no queue runs none of its jobs
builder.Services.AddSingleton<IAccessPolicy, AccessPolicy>(); // required: the app's authorization

var app = builder.Build();
app.MapLeveeOperations(Authentication.Principal);           // the caller, from the request: the app's authentication
// end-snippet
app.Run();
