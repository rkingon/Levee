using Examples.Adapters;
using Examples.Application;
using Examples.Contracts;
using Levee;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;

namespace Examples.Composition;

/// <summary>The registration every process of the app shares; each Host maps its own surfaces and makes its own principals.</summary>
public static class ExamplesComposition
{
    // begin-snippet: credential-leads
    // Each kind's lead its credentials are issued under: an API key, a registered client's id and secret, a client a third
    // party registers. One the app moves off stays retired, new("<new>_", "<old>_"), so what it issued keeps working.
    private static CredentialLeads Leads { get; } = new CredentialLeads
    {
        RegisteredClients = new("examples_"),
        ThirdPartyClients = new("examplesc_"),
        ApiKeys = new("examplesk_"),
    };
    // end-snippet

    public static IServiceCollection AddExamples(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        // begin-snippet: postgres-registration
        // The runtime role, never the owner: Postgres:Logins:app, on the server Postgres:Host names, over verified TLS outside Development.
        services.AddSingleton(_ => LeveeDataSource.Create(configuration, environment, "app"));
        services.AddDbContext<AppDbContext>((provider, options) => options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>()));
        // end-snippet

        // begin-snippet: composition
        services.AddLeveeOperations(configuration, o => o // generated: the catalog, the dispatcher, every handler and adapter, ports bound
            .Membership(m => m.Role("owner", "owner", "member").Role("member", "member") // who belongs to a tenant, and what each role grants
                .Assignable("member")) // what a role a tenant defines may grant
            .Invitations(i => i
                .Deliver(invite => new SendInvitationEmail(invite.Id, invite.Address, invite.Partition, string.Join(", ", invite.RoleNames), invite.Expires, invite.InvitedBy, // an invitation's email,
                    SendId: $"invitation:{invite.Id}:{invite.Expires.ToUnixTimeMilliseconds()}")) // one send per invitation and expiry (Levee.Invitations)
                .DeliverToParents(invite => new SendOrganizationInvitationEmail(invite.Id, invite.Address, invite.Partition, string.Join(", ", invite.RoleNames), invite.Expires, // an organization's,
                    invite.InvitedBy, SendId: $"organization-invitation:{invite.Id}:{invite.Expires.ToUnixTimeMilliseconds()}"))) // the staff's invite too
            // begin-snippet: webhooks-composition
            .Webhooks(w => w.Deliver(due => new DeliverEvent(due.Delivery, due.Scope))) // each tenant's events sent to its endpoints (Levee.Webhooks)
            // end-snippet
            .Staff() // the platform's staff, granted by address or domain (IStaff)
            .CredentialLeads(Leads) // the prefixes of the credentials it hands out, the same its owner's migration writes
            .Events(e => e.Drains(services, configuration, environment))); // product events, to the app's drains
        services.AddLeveePostgres<AppDbContext>();                  // the unit of work
        services.AddLeveeOxbow(                                    // Oxbow in the operation's transaction, enqueued as the runtime role;
                _ => LeveeDataSource.Create(configuration, environment, "jobs"), // its queue worked as the jobs role, never the app's
                o =>
                {
                    o.Queues["default"] = new QueueOptions { MaxWorkers = 10 };
                    o.Queues["acme-chat-sockets"] = new QueueOptions { MaxWorkers = 20 }; // a worker for each chat socket a node may hold
                })
            .AddLeveeJobs()                                         // IJobs on top. A process that works no queue runs none of its jobs
            .AddArgsEncryption(_ => { });                           // seals what a vendor's delivery keeps, over the key ring every node shares
        services.AddTextsInbox()                                    // an organization's texts, read from its line
            .AddAcmeEventsInbox()                                   // Acme's events for a tenant's account, read from its connection
            .AddCmsInbox()                                          // the platform's CMS account, as the system
            .AddSchedulerInbox();                                   // the platform's own scheduler account, as the system
        services.AddSingleton<IAccessPolicy, AccessPolicy>();       // required: the app's authorization
        // end-snippet

        services.AddEventStorage(configuration); // the S3 drain's client, where a bucket is set
        services.AddAcmeStatementsInbox(); // a vendor with no webhook, polled
        services.AddShortCodeInbox(); // the platform's short code, each text handed to its project
        services.AddTelnyxInbox(); // the platform's number on Telnyx, signed with Ed25519
        services.AddAcmeChatInbox(); // a tenant's chat, pushed over a socket held open
        services.AddRestoreLog(); // a record that outlives its operation's rollback
        services.AddOperatorAdmission(); // an operator's credential, held to the operators the platform keeps
        services.AddCredentialOpeningsLog(); // every open of a tenant's sealed credential, off the send's path
        services.AddScoped<IJobPrincipals, JobMembers>(); // a member's job runs as that member
        services.AddOrganizationFounding(); // the app's own organization row, made as staff found one
        return services;
    }
}
