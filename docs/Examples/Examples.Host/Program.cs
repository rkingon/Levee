using Examples.Adapters;
using Examples.Composition;
using Examples.Host;
using Levee;
using Levee.AspNetCore;
using Levee.Caching;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Oxbow;

var builder = WebApplication.CreateBuilder(args);
// begin-snippet: postgres-registration
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(builder.Configuration.GetConnectionString("Postgres")!)); // the runtime role, never the owner
builder.Services.AddDbContext<AppDbContext>((services, options) => options.UseNpgsql(services.GetRequiredService<NpgsqlDataSource>()));
// end-snippet

// begin-snippet: telemetry-exporter
var telemetry = builder.Services.AddOpenTelemetry()
    .WithTracing(t => t.AddSource(LeveeTelemetry.ActivitySourceName, "Oxbow").AddAspNetCoreInstrumentation())
    .WithMetrics(m => m.AddMeter(LeveeTelemetry.MeterName, "Oxbow").AddAspNetCoreInstrumentation());
if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
{
    telemetry.UseOtlpExporter(); // Aspire's dashboard, or the product's collector
}
// end-snippet

// begin-snippet: cache-registration
// ICache over HybridCache: this process's memory, and the distributed store when one is registered (Valkey, by
// AddStackExchangeRedisCache). Another process keeps what it holds in memory until LocalCacheExpiration: invalidation reaches
// the store and this process alone.
builder.Services.AddLeveeCaching(o => o.DefaultEntryOptions = new()
{
    Expiration = TimeSpan.FromMinutes(5),
    LocalCacheExpiration = TimeSpan.FromSeconds(30),
});
// end-snippet

builder.Services.AddRestoreLog(); // a record that outlives its operation's rollback
builder.Services.AddOperatorAdmission(); // an operator's credential, held to the operators the platform keeps

// begin-snippet: host-sign-in
// The access token a web's sign-in saved and forwards, validated against the identity provider; its claims keep their names.
builder.Services.AddAuthentication().AddJwtBearer(options =>
{
    options.Authority = builder.Configuration["Identity:Authority"];
    options.Audience = builder.Configuration["Identity:Audience"];
    options.MapInboundClaims = false;
});
// end-snippet

// begin-snippet: host
builder.Services.AddLeveeOperations(builder.Configuration); // generated: the catalog, the dispatcher, every handler and adapter, ports bound
builder.Services.AddLeveePostgres<AppDbContext>();          // the unit of work
builder.Services.AddLeveeOxbow(                            // Oxbow in the operation's transaction, enqueued as the runtime role;
        _ => NpgsqlDataSource.Create(builder.Configuration.GetConnectionString("Jobs")!), // its queue worked as the jobs role, never the app's
        o => o.Queues["default"] = new QueueOptions { MaxWorkers = 10 })
    .AddLeveeJobs()                                         // IJobs on top. A process that works no queue runs none of its jobs
    .AddDrains(builder.Configuration);                      // product events, to the app's drains
builder.Services.AddSingleton<IAccessPolicy, AccessPolicy>(); // required: the app's authorization

var app = builder.Build();
app.UseAuthentication();                                    // who the request is, before the pipeline asks
app.MapLeveeOperations(Authentication.Principal);           // the caller, from the request: the app's authentication
// end-snippet
app.Run();
