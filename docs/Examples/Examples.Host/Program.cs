using Examples.Adapters;
using Examples.Host;
using Levee;
using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Oxbow;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<AppDbContext>(options => options.UseNpgsql(builder.Configuration.GetConnectionString("Postgres")));

// begin-snippet: host
builder.Services.AddLeveeOperations(builder.Configuration); // generated: the catalog, the dispatcher, every handler and adapter, ports bound
builder.Services.AddLeveePostgres<AppDbContext>();          // the unit of work
builder.Services.AddLeveeOxbow(o => o.Queues["default"] = new QueueOptions { MaxWorkers = 10 }) // Oxbow in the operation's transaction;
    .AddLeveeJobs()                                         // IJobs on top. A process that works no queue runs none of its jobs
    .AddDrains(builder.Configuration);                      // product events, to the app's drains
builder.Services.AddSingleton<IAccessPolicy, AccessPolicy>(); // required: the app's authorization

var app = builder.Build();
app.MapLeveeOperations(Authentication.Principal);           // the caller, from the request: the app's authentication
// end-snippet
app.Run();
