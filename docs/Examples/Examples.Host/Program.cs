using Examples.Composition;
using Examples.Contracts;
using Examples.Host;
using Examples.Onboarding.Host;
using Examples.Projection;
using Levee;
using Levee.AspNetCore;
using Levee.Identity;
using Levee.Mcp;
using Levee.Generated;
using Microsoft.AspNetCore.DataProtection;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);
// begin-snippet: telemetry-exporter
var telemetry = builder.Services.AddOpenTelemetry()
    .WithTracing(t => t.AddSource(LeveeTelemetry.ActivitySourceName, "Oxbow").AddAspNetCoreInstrumentation())
    .WithMetrics(m => m.AddMeter(LeveeTelemetry.MeterName, "Oxbow").AddAspNetCoreInstrumentation());
if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
{
    telemetry.UseOtlpExporter(); // Aspire's dashboard, or the product's collector
}
// end-snippet

// begin-snippet: public-api-document
// The public API's document, its routes alone; how a caller signs in is the app's to add.
builder.Services.AddLeveeOpenApi("public");
// end-snippet

// begin-snippet: identity-host
// Sign-in, composed the same way in every app: Identity's users and OpenIddict's tokens, their tables on a role of their own
// (Postgres:Logins:identity), which no connection of the app's reads; and the API keys a tenant's integrations call with. Its
// methods are the app's to declare, none assumed: here a passkey or an emailed code, no password at all, guests who keep what
// they made once they verify; who signs into which web, as what, and which tenant's clients are issued a token, the app's to
// decide, an organization's too; and the third-party clients a member lets act for them (Connectors.cs).
builder.AddLeveeHost(host => host.Identity(o => o.TakeNamedConnectors(builder).SignIn
        .Passkeys()
        // The vendor's key is made here, where a code is sent: its address and expiry, never the code.
        .EmailCodes(code => new SendSignInEmail(code.Address, code.Code, code.Expires, $"sign-in:{code.Address}:{code.Expires.ToUnixTimeMilliseconds()}"))
        .SmsCodes(code => new SendSignInText(code.Address, code.Code, code.Expires, $"sign-in:{code.Address}:{code.Expires.ToUnixTimeMilliseconds()}"))
        .Guests(guest => new KeepGuestWork(guest.Partition, guest.Member))
        .Decides(attempt => new DecideSignIn(attempt.Subject, attempt.Client, attempt.Guest, attempt.ThirdParty, attempt.Staff,
            Belongs: attempt.Memberships.Count > 0 || attempt.Invitations.Count > 0))
        .SignsOut(ended => new SignedOut(ended.Subject, ended.Session))
        .AdmitsClients(attempt => new AdmitClient(attempt.ScopeKey))
        .AdmitsParentClients(attempt => new AdmitOrganizationClient(attempt.Parent)))
    .ApiKeys()
    // begin-snippet: inbound-map
    .Webhook<TextsInbound>("/webhooks/texts/{connection}") // kept, answered, then processed as the connection
    // end-snippet
    .Webhook<AcmeEventsInbound>("/webhooks/acme/{connection}")
    .Webhook<CmsInbound>("/webhooks/cms/{connection}")
    .Webhook<SchedulerInbound>("/webhooks/scheduler/{connection}")); // each route names its account's id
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

// begin-snippet: mcp-http-server
// MCP over HTTP: each call as its request's own caller, made from its token as /ops makes it (a member's consented app's
// delegate among them), through the pipeline.
var mcp = builder.Services.AddMcpServer().WithHttpTransport()
    .WithLeveeOperations(request => ValueTask.FromResult(request.User is { } user ? LeveeSignIn.Principal(user) : null));
// end-snippet
// begin-snippet: public-mcp-tools-host
mcp.WithNotesTools(user => user is not null ? LeveeSignIn.Principal(user) : null); // the product's named tools, beside Levee's
// end-snippet

// begin-snippet: host
builder.Services.AddExamples(builder.Configuration, builder.Environment); // Composition's: the operations, the unit of work, the jobs, the policy

var app = builder.Build();
app.UseAuthentication();                                    // who the request is, before the pipeline asks
app.UseAuthorization();                                     // after it, so Identity's own pages read their cookie first
app.MapLeveeHost();                                         // what it serves of Levee's modules: Identity's pages, the token endpoints, the webhooks
app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User)); // the caller, made from the token by generated code
// end-snippet
// begin-snippet: host-health
// The orchestrator's probes, which carry no credential: /health/live while the process answers, /health/ready while every
// role the Host connects as reaches the database, and every check the app adds passes. Each answers its status alone.
app.MapLeveeHealth().AllowAnonymous();
// end-snippet
// begin-snippet: mcp-http-resource
// A resource third-party clients may be consented to, for what a member may do, and what staff may connect a client for: its
// metadata served, a token for it taken here alone. Staff make a role only holding every word of it (access.beyond_issuer):
// founding an organization makes its owner, of the top role, and an invitation makes the role it names, so the top role's
// words are offered beside the administration's.
app.MapMcp("/mcp").LeveeResource("Examples", "member")
    .LeveeStaffAccess("platform-admin", "levee.directory.read", "levee.directory.write", "owner", "member");
// end-snippet
// begin-snippet: public-api-map
app.MapNotesApi(http => LeveeSignIn.Principal(http.User)); // the public API, as the same caller
app.MapOpenApi();                          // /openapi/public.json
// end-snippet
// begin-snippet: host-part-map
app.MapOnboarding(http => LeveeSignIn.Principal(http.User)); // a module's Host part, its callers made as every request's
// end-snippet
// begin-snippet: webhook-map
app.MapNotesWebhook(WebhookCallers.CallerAsync);     // the caller, the connection whose signature verified
app.MapNotesFormWebhook(WebhookCallers.CallerAsync);
// end-snippet
app.Run();
