using System.Text.Json;
using System.Text.Json.Nodes;

namespace Levee.Cli;

/// <summary>
/// What <c>new --sign-in</c> adds: sign-in's wiring, the same in every app (its module and Host side, the Host's sign-in, the
/// Tool's store and webs' clients, the fixture's role), and the app's two choices as stubs that refuse until they're written,
/// never a default that ships: how a code goes out, and who signs into which web.
/// </summary>
internal static partial class NewApp
{
    /// <summary>The error the code's delivery answers until the app writes it.</summary>
    internal const string DeliveryUnwired = "sign_in.delivery_unwired";

    private static void SignIn(Dictionary<string, string> files, string name, NewAppShape shape)
    {
        files[$"src/{name}.Contracts/SignIn/SignIn.cs"] = $$"""
            using Levee;

            namespace {{name}}.Contracts.SignIn;

            // A sign-in code's delivery, sent by Levee.Identity as the platform (IdentitySender.Subject) as a person asks for one:
            // the address personal, the code a secret the audit never keeps, the send id made where the Host declares the method.
            [Operation("sign_in.send_code", "sign-in", Summary = "Emails a one-time sign-in code.", Internal = true, Unscoped = true,
                Effects = Effects.External, Idempotency = Idempotency.Idempotent, Errors = ["{{DeliveryUnwired}}"])]
            public sealed record SendSignInCode([property: Personal] string To, [property: Secret] string Code, DateTimeOffset Expires, [property: Personal] string SendId)
                : IOperation<Unit>;

            // Who signs into which of the app's webs (its client), and as what: asked by Levee.Identity as the platform as someone
            // signs into one, and again for every token it issues, so what it reads is read each time.
            [Operation("sign_in.decide", "sign-in", Summary = "Decides who signs into which web, and as what.", Internal = true, Unscoped = true)]
            public sealed record DecideSignIn(string Subject, string Client, bool Guest) : IOperation<SignInAs>;

            """;
        files[$"src/{name}.Application/SignIn/SignInHandlers.cs"] = $$"""
            using Levee;
            using Microsoft.Extensions.Logging;
            using {{name}}.Contracts.SignIn;

            namespace {{name}}.Application.SignIn;

            // A stub, refusing until it's written: no code goes anywhere, so no one signs in by one.
            internal sealed class SendSignInCodeHandler : IOperationHandler<SendSignInCode, Unit>
            {
                public Task<Result<Unit>> HandleAsync(SendSignInCode operation, OperationContext context, CancellationToken ct) =>
                    Task.FromResult<Result<Unit>>(Error.Unavailable("{{DeliveryUnwired}}", "Sign-in sends no code yet: SendSignInCodeHandler is the scaffold's stub. "
                        + "Fix: send it through the app's mail port (a [Port] whose send's key is its [SendId]) and its vendor's adapter (dotnet levee generate adapter "
                        + "<Vendor> --port <YourMailer> --transport http --acts bykey --write), the send marked [Delivers(DeliveryChannel.Email)] so dotnet levee dev's "
                        + "inbox shows the code, its words rendered there from a template (dotnet levee generate emails writes one); then drop \"{{DeliveryUnwired}}\" from SendSignInCode's Errors and its test's Outcomes.Failed, which LEVEE127 then stops asking for "
                        + "(dotnet levee docs sign-in.md#from-the-scaffold)."));
            }

            // A stub, refusing until it's written: no one signs into any web. Who does (a member, an invitee, anyone), into which
            // web and as what, is the app's. The browser is told only that sign-in didn't finish, so the log says why.
            internal sealed class DecideSignInHandler(ILogger<DecideSignInHandler> log) : IOperationHandler<DecideSignIn, SignInAs>
            {
                private static readonly Action<ILogger, string, Exception?> Unwritten = LoggerMessage.Define<string>(LogLevel.Warning, new EventId(1, "SignInUnwritten"),
                    "No one signs into {Client}: DecideSignInHandler is the scaffold's stub, which refuses everyone. "
                    + "Fix: answer who signs into which web and as what, from the app's own data: SignInAs.Person for someone it admits there (a member, "
                    + "an invitee), SignInAs.Guest for a guest of a web that takes them, SignInAs.Refused otherwise; then its test asserts that "
                    + "(dotnet levee docs sign-in.md#staff-and-who-signs-into-which-web).");

                public Task<Result<SignInAs>> HandleAsync(DecideSignIn operation, OperationContext context, CancellationToken ct)
                {
                    Unwritten(log, operation.Client, null);
                    return Task.FromResult<Result<SignInAs>>(SignInAs.Refused);
                }
            }

            """;
        files[$"tests/{name}.PipelineTests/SignIn/SignInTests.cs"] = $$"""
            using Levee;
            using Levee.Testing;
            using Microsoft.Extensions.DependencyInjection;
            using {{name}}.Contracts.SignIn;

            namespace {{name}}.PipelineTests.SignIn;

            /// <summary>What Levee.Identity sends, sent as it sends it: as the platform, IdentitySender.Subject.</summary>
            public sealed class SignInTests(PipelineFixture pipeline)
            {
                private static readonly SystemPrincipal Sender = new(IdentitySender.Subject);

                private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

                private static CancellationToken Ct => TestContext.Current.CancellationToken;

                [Fact]
                public async Task A_code_goes_nowhere_until_its_delivery_is_written()
                {
                    var sent = await Dispatcher.SendAsync(new SendSignInCode("ada@example.com", "123456", DateTimeOffset.UtcNow.AddMinutes(10), "sign-in:ada@example.com:0"), Sender, Ct);

                    Outcomes.Failed(sent, ErrorKind.Unavailable, "{{DeliveryUnwired}}");
                }

                [Fact]
                public async Task No_one_signs_into_a_web_until_the_decision_is_written()
                {
                    var decided = await Dispatcher.SendAsync(new DecideSignIn("ada", "portal", Guest: false), Sender, Ct);

                    Assert.True(decided.IsSuccess, decided.Error?.Message);
                    Assert.Equal(SignInAs.Refused, decided.Value);
                }
            }

            """;
        // Each web's Development client, added by generate web as it writes the web: a deploy sets its own from its secrets.
        files[$"src/{name}.Tool/{DevelopmentSettings}"] = WebClients.Empty;
    }

    /// <summary>A process's Development settings: the Tool's hold the scaffold's webs' clients, each web its own (<see cref="WebClients"/>).</summary>
    internal const string DevelopmentSettings = "appsettings.Development.json";

    // The fixture's sign-in store, as the Tool sets it up every deploy, before the Host is built.
    private const string FixtureSignInStore = """

                // Sign-in's store, as the Tool sets it up every deploy: its role, its tables, its grants; the Host is given the role's login.
                await using (var owner = NpgsqlDataSource.Create(_postgres.Owner))
                {
                    await using (var role = owner.CreateCommand($"{LeveeSchema.Roles("identity")}\nalter role identity password 'identity';"))
                    {
                        await role.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
                    }
                    await LeveeIdentitySetup.MigrateAsync(owner, TestContext.Current.CancellationToken);
                    await using (var grants = owner.CreateCommand(LeveeIdentitySetup.Grants("identity")))
                    {
                        await grants.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
                    }
                }
        """;

    private static string SignInAgents(string name) => $$"""
        - **Sign-in** is the Host's, Levee.Identity (`dotnet levee docs sign-in.md`): its methods in `src/{{name}}.Host/Program.cs`, its
          store set up by the Tool every deploy, and each web a client the Tool registers from `Identity:Webs:<Web>` once it
          knows the web's URL. Two stubs in `src/{{name}}.Application/SignIn` refuse until they're written, so no one signs in
          yet: `SendSignInCodeHandler` sends no code (its message says how it's sent) and `DecideSignInHandler` admits no one
          (who signs into which web is the app's). Outside Development the Host needs its certificates (`Identity:Signing`,
          `Identity:Encryption`) and each web its `Identity:Authority`, `ClientId` and `ClientSecret`.
        """;

    /// <summary>
    /// The catalog <c>new --sign-in</c> publishes: the scaffold's operation and sign-in's two, as its build serves them
    /// (ScaffoldCatalogTests proves it), so its first build changes nothing it published.
    /// </summary>
    internal static string SignInCatalog(string name) =>
        Marked(Marked(Marked(SignInCatalog0200(name), "to", "personal"), "code", "secret"), "sendId", "personal");

    /// <summary>The one 0.20.0 to 0.33.1 wrote, which an app they scaffolded may still hold.</summary>
    internal static string SignInCatalog0200(string name) => $$"""
        {
          "operations": [
            {
              "name": "health.ping",
              "access": "anyone",
              "effects": "read",
              "idempotency": "safe",
              "platform": false,
              "scope": "unscoped",
              "internal": false,
              "streams": false,
              "handled": true,
              "summary": "Answers with the platform's time.",
              "type": "{{name}}.Contracts.Health.Ping",
              "result": "{{name}}.Contracts.Health.Pong",
              "replayable": true,
              "errors": [],
              "refusals": [
                "access.unconfigured"
              ],
              "types": {
                "{{name}}.Contracts.Health.Ping": {
                  "kind": "record",
                  "members": []
                },
                "{{name}}.Contracts.Health.Pong": {
                  "kind": "record",
                  "members": [
                    {
                      "name": "at",
                      "type": "DateTimeOffset"
                    }
                  ]
                }
              }
            },
            {
              "name": "sign_in.decide",
              "access": "sign-in",
              "effects": "read",
              "idempotency": "safe",
              "platform": false,
              "scope": "unscoped",
              "internal": true,
              "streams": false,
              "handled": true,
              "summary": "Decides who signs into which web, and as what.",
              "type": "{{name}}.Contracts.SignIn.DecideSignIn",
              "result": "Levee.SignInAs",
              "replayable": true,
              "errors": [],
              "refusals": [
                "access.unconfigured"
              ],
              "event": null,
              "types": {
                "{{name}}.Contracts.SignIn.DecideSignIn": {
                  "kind": "record",
                  "members": [
                    {
                      "name": "subject",
                      "type": "string"
                    },
                    {
                      "name": "client",
                      "type": "string"
                    },
                    {
                      "name": "guest",
                      "type": "bool"
                    }
                  ]
                },
                "Levee.SignInAs": {
                  "kind": "enum",
                  "values": [
                    "refused",
                    "person",
                    "staff",
                    "guest"
                  ]
                }
              }
            },
            {
              "name": "sign_in.send_code",
              "access": "sign-in",
              "effects": "external",
              "idempotency": "idempotent",
              "platform": false,
              "scope": "unscoped",
              "internal": true,
              "streams": false,
              "handled": true,
              "summary": "Emails a one-time sign-in code.",
              "type": "{{name}}.Contracts.SignIn.SendSignInCode",
              "result": "Unit",
              "replayable": true,
              "errors": [
                "sign_in.delivery_unwired"
              ],
              "refusals": [
                "access.unconfigured"
              ],
              "types": {
                "{{name}}.Contracts.SignIn.SendSignInCode": {
                  "kind": "record",
                  "members": [
                    {
                      "name": "to",
                      "type": "string"
                    },
                    {
                      "name": "code",
                      "type": "string"
                    },
                    {
                      "name": "expires",
                      "type": "DateTimeOffset"
                    },
                    {
                      "name": "sendId",
                      "type": "string"
                    }
                  ]
                }
              }
            }
          ],
          "events": [],
          "tested": {
            "operations": {
              "health.ping": {
                "sent": true,
                "codes": []
              },
              "sign_in.decide": {
                "sent": true,
                "codes": []
              },
              "sign_in.send_code": {
                "sent": true,
                "codes": [
                  "sign_in.delivery_unwired"
                ]
              }
            },
            "vendors": {}
          }
        }

        """;

    private static string Marked(string catalog, string member, string mark) => catalog.Replace($"""
                      "name": "{member}",
                      "type": "string"
        """, $"""
                      "name": "{member}",
                      "type": "string",
                      "{mark}": true
        """, StringComparison.Ordinal);
}

/// <summary>
/// The scaffold's webs' Development clients: each in the Tool's settings, which it registers from (<c>Identity:Webs:&lt;Web&gt;</c>),
/// and in the web's own (<c>Identity:ClientId</c>, <c>Identity:ClientSecret</c>), one id and secret on both sides. A deploy
/// sets its own from its secret store.
/// </summary>
internal static class WebClients
{
    public const string Empty = """
        {
          "Identity": {
            "Webs": {}
          }
        }

        """;

    private static readonly JsonSerializerOptions Written = new() { WriteIndented = true, IndentSize = 2 };

    public static string ClientId(string web) => web.ToLowerInvariant();

    public static string Secret(string web) => $"{ClientId(web)}-development-secret";

    /// <summary>
    /// The Tool's settings with <paramref name="web"/>'s client, and the client: added where there's none, kept as the app set it
    /// where there is; null where they hold no <c>Identity:Webs</c>, a Tool the scaffold didn't write. Keys are matched as
    /// configuration matches them, whatever their case.
    /// </summary>
    public static (string Settings, string? ClientId, string? Secret)? Of(string settings, string web)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(settings, documentOptions: new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException)
        {
            return null;
        }
        // A key spelling a path of its own (Admin:ClientId) is configuration the scaffold didn't write: left as it is.
        var identity = Key(root as JsonObject, "Identity") as JsonObject;
        if (Key(identity, "Webs") is not JsonObject webs
            || new[] { (JsonObject)root!, identity!, webs }.SelectMany(o => o).Any(p => p.Key.Contains(':', StringComparison.Ordinal)))
        {
            return null;
        }
        if (Key(webs, web) is JsonObject kept)
        {
            return (settings, (string?)Key(kept, "ClientId"), (string?)Key(kept, "Secret"));
        }
        webs[web] = new JsonObject { ["ClientId"] = ClientId(web), ["Secret"] = Secret(web) };
        return (root!.ToJsonString(Written) + "\n", ClientId(web), Secret(web));
    }

    /// <summary>The Tool's settings with <paramref name="web"/>'s client, as <see cref="Of"/> makes them.</summary>
    public static string? With(string settings, string web) => Of(settings, web)?.Settings;

    private static JsonNode? Key(JsonObject? node, string key) =>
        node?.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>The web's Development settings: its client, as the Tool registers it.</summary>
    public static string Web(string web) => Web(ClientId(web), Secret(web));

    public static string Web(string clientId, string secret) => new JsonObject
    {
        ["Identity"] = new JsonObject { ["ClientId"] = clientId, ["ClientSecret"] = secret },
    }.ToJsonString(Written) + "\n";
}
