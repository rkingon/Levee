using Examples.Adapters;
using Examples.Composition;
using Examples.Contracts;
using Examples.Host;
using Examples.Projection;
using Levee;
using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Identity;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Oxbow;

var builder = WebApplication.CreateBuilder(args);
// begin-snippet: postgres-registration
// The runtime role, never the owner: Postgres:Logins:app, on the server Postgres:Host names, over verified TLS outside Development.
builder.Services.AddSingleton(_ => LeveeDataSource.Create(builder.Configuration, builder.Environment, "app"));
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

builder.Services.AddRestoreLog(); // a record that outlives its operation's rollback
builder.Services.AddOperatorAdmission(); // an operator's credential, held to the operators the platform keeps
builder.Services.AddCredentialOpeningsLog(); // every open of a tenant's sealed credential, off the send's path
builder.Services.AddScoped<IJobPrincipals, JobMembers>(); // a member's job runs as that member

// begin-snippet: public-api-document
// The public API's document, its routes alone; how a caller signs in is the app's to add.
builder.Services.AddLeveeOpenApi("public");
// end-snippet

// begin-snippet: identity-host
// Sign-in, composed the same way in every app: Identity's users and OpenIddict's tokens, their tables on a role of their own
// (Postgres:Logins:identity), which no connection of the app's reads; and the API keys a tenant's integrations call with. Its
// methods are the app's to declare, none assumed: here a passkey or an emailed code, no password at all, and guests who keep
// what they made once they verify.
builder.Services.AddLeveeIdentity(builder.Configuration, builder.Environment, o => o.SignIn
        .Passkeys()
        .EmailCodes(code => new SendSignInEmail(code.Address, code.Code, code.Expires))
        .Guests(guest => new KeepGuestWork(guest.Partition, guest.Member)))
    .AddLeveeApiKeys();
// end-snippet

// begin-snippet: deploy-key-ring
// One key ring for every replica, under one application name: what one seals (a credential, a job's input, a cookie) the
// others open. Its keys are protected at rest as the hosting allows (a KMS key, a certificate).
var keyRing = builder.Services.AddDataProtection().SetApplicationName("examples");
if (builder.Configuration["DataProtection:Keys"] is { Length: > 0 } keys)
{
    keyRing.PersistKeysToFileSystem(new DirectoryInfo(keys)); // a volume every replica mounts
}
// end-snippet

// begin-snippet: host
builder.Services.AddLeveeOperations(builder.Configuration, o => o // generated: the catalog, the dispatcher, every handler and adapter, ports bound
    .Membership(m => m.Role("owner", "owner", "member").Role("member", "member") // who belongs to a tenant, and what each role grants
        .Invitations(invite => new SendInvitationEmail(invite.Id, invite.Address, invite.Partition, invite.Role, invite.Expires)))); // an invitation's email
builder.Services.AddLeveePostgres<AppDbContext>();          // the unit of work
builder.Services.AddLeveeOxbow(                            // Oxbow in the operation's transaction, enqueued as the runtime role;
        _ => LeveeDataSource.Create(builder.Configuration, builder.Environment, "jobs"), // its queue worked as the jobs role, never the app's
        o => o.Queues["default"] = new QueueOptions { MaxWorkers = 10 })
    .AddLeveeJobs()                                         // IJobs on top. A process that works no queue runs none of its jobs
    .AddDrains(builder.Configuration, builder.Environment)  // product events, to the app's drains
    .AddArgsEncryption(_ => { });                           // seals what a vendor's delivery keeps, over the key ring every node shares
builder.Services.AddTextsInbox()                            // an organization's texts, read from its line
    .AddAcmeEventsInbox()                                   // Acme's events for a tenant's account, read from its connection
    .AddCmsInbox()                                          // the platform's CMS account, as the system
    .AddSchedulerInbox();                                   // the platform's own scheduler account, as the system
builder.Services.AddSingleton<IAccessPolicy, AccessPolicy>(); // required: the app's authorization

var app = builder.Build();
app.UseAuthentication();                                    // who the request is, before the pipeline asks
app.UseAuthorization();                                     // after it, so Identity's own pages read their cookie first
app.MapLeveeIdentity();                                     // Identity's pages and the token endpoints
app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User)); // the caller, made from the token by generated code
// end-snippet
// begin-snippet: public-api-map
app.MapNotesApi(http => LeveeSignIn.Principal(http.User)); // the public API, as the same caller
app.MapOpenApi();                          // /openapi/public.json
// end-snippet
// begin-snippet: webhook-map
app.MapNotesWebhook(WebhookCallers.CallerAsync);     // the caller, the connection whose signature verified
app.MapNotesFormWebhook(WebhookCallers.CallerAsync);
// end-snippet
// begin-snippet: inbound-map
app.MapLeveeWebhook<TextsInbound>("/webhooks/texts/{connection}"); // kept, answered, then processed as the connection
// end-snippet
app.MapLeveeWebhook<AcmeEventsInbound>("/webhooks/acme/{connection}");
app.MapLeveeWebhook<CmsInbound>("/webhooks/cms/{connection}");
app.MapLeveeWebhook<SchedulerInbound>("/webhooks/scheduler/{connection}"); // each route names its account's id
app.Run();
