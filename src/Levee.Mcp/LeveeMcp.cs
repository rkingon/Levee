using System.Diagnostics;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Levee.Mcp;

/// <summary>How the catalog is projected as MCP tools.</summary>
public sealed class LeveeMcpOptions
{
    /// <summary>
    /// Who a call runs as, in-process (the request's user, a turn's agent), or null for no one. Required unless <see cref="Send"/>
    /// is set. It's who a <c>tools/list</c> is for too, asked with that request and no <see cref="RequestContext{TParams}.Params"/>,
    /// and listed as <c>GET /ops</c> lists them: what the access policy and the admissions list (<see cref="IAccessPolicy.ListsAsync"/>),
    /// within their credential's access words.
    /// </summary>
    public Func<RequestContext<CallToolRequestParams>, ValueTask<Principal?>>? Principal { get; set; }

    /// <summary>Narrows the tools further, by an operation's metadata, say.</summary>
    public Func<OperationDescriptor, bool>? Include { get; set; }

    /// <summary>
    /// Inputs the server supplies rather than the model (a turn's id), by their name on the wire: taken out of every tool's
    /// schema, and filled from <see cref="Bind"/> on each call, over anything the model sent.
    /// </summary>
    public IReadOnlyCollection<string> BoundInputs { get; set; } = [];

    /// <summary>The values of <see cref="BoundInputs"/> for a call: asynchronous, so it can look them up itself rather than rely on <see cref="Principal"/> having run first.</summary>
    public Func<RequestContext<CallToolRequestParams>, OperationDescriptor, ValueTask<IReadOnlyDictionary<string, JsonElement>>>? Bind { get; set; }

    /// <summary>A result as content other than its JSON (an image the model should see), or null for the JSON.</summary>
    public Func<OperationDescriptor, JsonElement, IList<ContentBlock>?>? Render { get; set; }

    /// <summary>
    /// How a call is sent when this process has no dispatcher: to the app over the wire (its <c>/ops</c>), for an MCP server
    /// that runs beside the client. The default sends in-process through the <see cref="Dispatcher"/>'s client path. Such a
    /// server projects no operation a module of Levee's own contributes for staff alone: those are the Host's own MCP server's,
    /// in-process, where the staff it serves are judged.
    /// </summary>
    public Func<RequestContext<CallToolRequestParams>, string, JsonElement, CancellationToken, Task<Result<JsonElement>>>? Send { get; set; }

    /// <summary>
    /// How a <c>tools/list</c> asks the app what its caller is shown, required with <see cref="Send"/>: the app's <c>GET /ops</c>
    /// answer, over the same wire, for the same request a call's <see cref="Send"/> is handed (with no
    /// <see cref="RequestContext{TParams}.Params"/>). The tools it doesn't name are left out; its failure fails the listing.
    /// </summary>
    public Func<RequestContext<CallToolRequestParams>, CancellationToken, Task<Result<JsonElement>>>? List { get; set; }

    /// <summary>The catalog to project, when the process has none of its own (a remote server: a Contracts project's <c>LeveeCatalog</c>).</summary>
    public OperationCatalog? Catalog { get; set; }
}

[Brief("Agents calling the platform's operations as tools",
    Shape = "WithLeveeOperations() on the app's MCP server builder: a tool per callable operation, sent through the dispatcher as the principal it resolves, listed as IAccessPolicy.ListsAsync and each IAdmission.ListsAsync list the caller.",
    Index = "`.WithLeveeOperations()` on the app's MCP server builder",
    Doc = "docs/clients.md#MCP")]
public static class LeveeMcpBuilderExtensions
{
    /// <summary>
    /// A tool for every operation a client may call (not internal, answering once), through the dispatcher's client path:
    /// authorized, scoped and audited like any call; listed to each caller as the access policy and the admissions list it
    /// (<see cref="IAccessPolicy.ListsAsync"/>, <see cref="IAdmission.ListsAsync"/>). A tool's name is its operation's with
    /// each dot an underscore (<c>notes.create</c> is <c>notes_create</c>); two operations that would share one fail at startup.
    /// </summary>
    public static IMcpServerBuilder WithLeveeOperations(this IMcpServerBuilder builder,
        Func<RequestContext<CallToolRequestParams>, ValueTask<Principal?>> principal, Func<OperationDescriptor, bool>? include = null)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return builder.WithLeveeOperations(o =>
        {
            o.Principal = principal;
            o.Include = include;
        });
    }

    /// <summary>As the other overload, with bound inputs, rendered results or a remote catalog (<see cref="LeveeMcpOptions"/>).</summary>
    public static IMcpServerBuilder WithLeveeOperations(this IMcpServerBuilder builder, Action<LeveeMcpOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        var mcp = new LeveeMcpOptions();
        configure(mcp);
        if (mcp.Send is null && mcp.Principal is null)
        {
            throw new InvalidOperationException("Levee's MCP tools need a Principal to send in-process, or a Send to the app over the wire.");
        }
        if (mcp.BoundInputs.Count > 0 && mcp.Bind is null)
        {
            throw new InvalidOperationException("BoundInputs are filled by Bind: set it.");
        }
        if (mcp.List is not null && mcp.Send is null)
        {
            throw new InvalidOperationException("List asks the app over the wire Send sends on, and there's no Send. Fix: set Send beside it, or leave List unset to list in-process.");
        }
        if (mcp.Send is not null && mcp.List is null)
        {
            throw new InvalidOperationException(
                "A server that sends each call to the app's /ops lists by it too: Send needs List, so tools/list shows each caller only what the app's GET /ops lists them. Fix: o.List = (request, ct) => <GET /ops over Send's wire, as the same caller, its answer handed back as it came>.");
        }
        builder.Services.AddSingleton<IProjectedTools>(services => new ProjectedTools(
            OperationTool.For(mcp.Catalog ?? services.GetRequiredService<OperationCatalog>(), mcp, services.GetService<OperationCatalog>())
                .ToDictionary(t => t.ProtocolTool.Name, t => new ProjectedTool(t.Descriptor, t.HandsOut), StringComparer.Ordinal)));
        builder.Services.AddOptions<McpServerOptions>().PostConfigure<IServiceProvider>((options, services) =>
        {
            var catalog = mcp.Catalog ?? services.GetService<OperationCatalog>()
                ?? throw new InvalidOperationException("No catalog to project: register Levee (AddLeveeOperations), or set LeveeMcpOptions.Catalog.");
            options.ToolCollection ??= [];
            var tools = OperationTool.For(catalog, mcp, services.GetService<OperationCatalog>());
            foreach (var tool in tools)
            {
                options.ToolCollection.Add(tool);
            }
            // The collection stays whole, the same for every session: a hidden tool is still called through the dispatcher,
            // refused as it always was, and no session's listing changes another's or notifies it.
            // A remote projection's listing is the caller's too: refused alike, its filtering by caller the platform's own.
            var named = tools.ToDictionary(t => t.ProtocolTool.Name, StringComparer.Ordinal);
            options.Filters.Request.ListToolsFilters.Add(next => async (request, ct) =>
                await OperationTool.ListAsync(await next(request, ct), request, named, mcp, services, ct));
        });
        return builder;
    }
}

internal sealed class ProjectedTools(IReadOnlyDictionary<string, ProjectedTool> tools) : IProjectedTools
{
    public ProjectedTool? Find(string tool) => tools.GetValueOrDefault(tool);
}

internal sealed class OperationTool(OperationDescriptor descriptor, Tool tool, LeveeMcpOptions mcp) : McpServerTool
{
    public override Tool ProtocolTool => tool;

    public override IReadOnlyList<object> Metadata => [];

    public OperationDescriptor Descriptor => descriptor;

    /// <summary>The inputs the model fills that carry access words the operation hands out; read as the tool is made, so a wrong mark fails at start.</summary>
    public IReadOnlyList<HandedOut> HandsOut { get; } = HandedOut.Of(descriptor.InputType, mcp.BoundInputs);

    private readonly HashSet<string> _inputs = OperationTools.Inputs(descriptor);

    private bool Takes(string input) => _inputs.Contains(input);

    /// <summary>The input that names the parent the operation runs at, where one carries it and the app doesn't bind it; none otherwise.</summary>
    private readonly string? _parent = ScopeInputs.NamesParent(descriptor) && ScopeInputs.Carrying(descriptor, parent: true) is { } carrier
        && !mcp.BoundInputs.Contains(carrier, StringComparer.OrdinalIgnoreCase) ? carrier : null;

    /// <summary>
    /// <paramref name="listed"/>, this tool, as a client a member connected to a whole parent is shown it: never asked for the
    /// parent, whose key it's never told. A copy: the one served is every session's.
    /// </summary>
    internal Tool Connected(Tool listed)
    {
        if (_parent is null)
        {
            return listed;
        }
        var copy = JsonSerializer.SerializeToNode(listed, McpJsonUtilities.DefaultOptions).Deserialize<Tool>(McpJsonUtilities.DefaultOptions)!;
        copy.InputSchema = JsonSerializer.SerializeToElement(OperationTools.Less(JsonSerializer.SerializeToNode(listed.InputSchema)!, [_parent]));
        return copy;
    }

    /// <summary>
    /// <paramref name="input"/> as <paramref name="caller"/>'s call sends it: one connected to a whole parent has its parent filled where
    /// the input, read as the platform reads it, names none. One it does name, by whichever input, goes on as it came, refused
    /// where it's another: never moved to the caller's own.
    /// </summary>
    internal JsonElement Filled(JsonElement input, Principal? caller)
    {
        if (_parent is null || caller is not IParentDelegatePrincipal { ParentKey: var parent }
            || input.EnumerateObject().Any(p => p.Name.Equals(_parent, StringComparison.OrdinalIgnoreCase)) || NamesParent(input))
        {
            return input;
        }
        var filled = JsonObject.Create(input)!;
        filled[_parent] = parent;
        return JsonSerializer.SerializeToElement(filled);
    }

    private bool NamesParent(JsonElement input)
    {
        try
        {
            // An input that doesn't read without its parent names none; one with an unset Guid for it reads as the empty one.
            return ContractWire.ReadInput(descriptor, input) is { IsSuccess: true, Value: IParentScopedOperation { ParentKey: var named } }
                && !string.IsNullOrWhiteSpace(named) && named != Guid.Empty.ToString();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The app's getter, on a member the client left unset.
            return false;
        }
    }

    /// <param name="serving">The catalog of the dispatcher this process sends through, where it has one.</param>
    public static List<OperationTool> For(OperationCatalog catalog, LeveeMcpOptions mcp, OperationCatalog? serving = null)
    {
        // Over the wire, what only staff are shown is left to the Host's own server; in-process, it's what the serving catalog holds, as it describes it: a module it doesn't compose has none.
        var tools = catalog.All.Select(d => d.StaffOnly && mcp.Send is null ? serving?.Find(d.Name) is { StaffOnly: true } held ? held : null : d)
            .OfType<OperationDescriptor>()
            .Where(d => OperationTools.Callable(d) && !(d.StaffOnly && mcp.Send is not null) && (mcp.Include?.Invoke(d) ?? true))
            .Select(d => new OperationTool(d, Describe(d, mcp.BoundInputs), mcp))
            .ToList();
        OperationTools.RefuseClash(tools, t => t.ProtocolTool.Name, t => t.Descriptor, "MCP");
        if (tools.FirstOrDefault(t => t.ProtocolTool.Name.Length > 64) is { } longest)
        {
            throw new InvalidOperationException($"{longest.Descriptor.Name} is too long a name for an MCP tool (64 characters).");
        }
        return tools;
    }

    private static Tool Describe(OperationDescriptor d, IReadOnlyCollection<string> bound)
    {
        var schema = OperationTools.Schema(d, bound);
        return new Tool
        {
            Name = OperationTools.Name(d),
            Title = d.Name,
            Description = OperationTools.Description(d),
            InputSchema = JsonSerializer.SerializeToElement(schema),
            Annotations = new ToolAnnotations
            {
                ReadOnlyHint = d.ReadOnly,
                IdempotentHint = d.Idempotency is Idempotency.Safe or Idempotency.Idempotent,
                // Nothing in the contract says a write only adds: refused on a repeat or not, its first call may remove.
                DestructiveHint = !d.ReadOnly,
                OpenWorldHint = d.Effects.HasFlag(Effects.External),
            },
        };
    }

    public override async ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Func<string, JsonElement, CancellationToken, Task<Result<JsonElement>>> send;
        Projected projected;
        Principal? caller = null;
        try
        {
            projected = await Projected.OfAsync(request);
            if (projected.Selection is { Stops: true } stopped)
            {
                return Failed(Error.Unauthenticated(stopped.Why!));
            }
            if (mcp.Send is { } remote)
            {
                send = (name, input, ct) => remote(projected.View, name, input, ct);
            }
            else
            {
                caller = await projected.MapAsync(mcp.Principal!);
                send = InProcess(projected, caller);
            }
        }
        catch (BlankSubjectException e)
        {
            // The host's bug, as over HTTP: logged with the fix, never the caller's to retry.
            var answer = BlankSubjectException.Answer(out var trace);
            if (request.Services?.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()?.CreateLogger("Levee.Mcp") is { } refused)
            {
                PrincipalRefusedMessage(refused, trace, e);
            }
            return Failed(answer);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            // The host's own lookup failing is answered as a problem, as over HTTP.
            var failed = request.Services?.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()?.CreateLogger("Levee.Mcp");
            if (failed is not null)
            {
                IdentifyFailedMessage(failed, descriptor.Name, e);
            }
            return Failed(Error.Unavailable(LeveeErrors.CallerUnconfirmed, "The caller couldn't be confirmed: try again."));
        }
        // Bind runs only for a tool that takes a bound input: an unrelated lookup can't fail the others.
        var bound = mcp.Bind is { } bind && mcp.BoundInputs.Any(Takes) ? await bind(projected.View, descriptor) : null;
        var log = request.Services?.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()?.CreateLogger("Levee.Mcp");
        return await CallAsync(send, request.Params?.Arguments, bound, cancellationToken, log, caller);
    }

    /// <summary>
    /// <paramref name="listed"/> as <c>GET /ops</c> lists it to the caller: in-process, by the same listing (the access policy, the
    /// admissions, the credential's access words); over the wire, as the app's own answers (<see cref="LeveeMcpOptions.List"/>).
    /// Only this projection's tools are judged.
    /// </summary>
    internal static async ValueTask<ListToolsResult> ListAsync(ListToolsResult listed, RequestContext<ListToolsRequestParams> request,
        IReadOnlyDictionary<string, OperationTool> tools, LeveeMcpOptions mcp, IServiceProvider root, CancellationToken ct)
    {
        var services = request.Services ?? root;
        var ours = listed.Tools.Where(t => tools.ContainsKey(t.Name)).Select(t => tools[t.Name].Descriptor).ToList();
        // A remote projection's platform lists by caller itself, asked through List; an in-process one asks its own listing.
        await using var listing = ours.Count > 0 && mcp.Send is null ? services.GetService<Dispatcher>()?.Listing() : null;
        var remote = mcp.List;
        // A credential presented and refused, or one that can't be attributed, is no one, as a call's and GET /ops' are, never
        // the anonymous caller it would resolve to.
        var credential = request.Services?.GetService<IRequestCredential>();
        if (ours.Count == 0 || (listing is null && remote is null && credential is null))
        {
            return listed;
        }
        var log = services.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()?.CreateLogger("Levee.Mcp");
        EvidenceSelection? selection = null;
        Principal? caller = null;
        Projected? projected = null;
        try
        {
            selection = credential is null ? null : await credential.SelectAsync(services, request.User is not null);
            if (selection is not { Stops: true } && (listing is not null || remote is not null))
            {
                // The delegate a call runs as, asked with no tool's parameters: its request is tools/list, its user the selection's.
                var asked = new RequestContext<CallToolRequestParams>(request.Server, request.JsonRpcRequest, null!) { Services = request.Services };
                projected = Projected.Of(asked, selection);
                caller = listing is null ? null : await projected.MapAsync(mcp.Principal!);
            }
        }
        catch (BlankSubjectException e)
        {
            var answer = BlankSubjectException.Answer(out var trace);
            if (log is not null)
            {
                PrincipalRefusedMessage(log, trace, e);
            }
            throw Refused(answer);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            if (log is not null)
            {
                IdentifyFailedMessage(log, RequestMethods.ToolsList, e);
            }
            throw Refused(Error.Unavailable(LeveeErrors.CallerUnconfirmed, "The caller couldn't be confirmed: try again."));
        }
        if (selection is { Stops: true } stopped)
        {
            throw Refused(Error.Unauthenticated(stopped.Why!));
        }
        if (listing is null && remote is null)
        {
            return listed;
        }
        HashSet<OperationDescriptor> shown = [];
        if (remote is not null)
        {
            var answered = await remote(projected!.View, ct);
            var names = answered.IsSuccess ? Listed(answered.Value) : throw Refused(answered.Error);
            shown = [.. ours.Where(d => names.Contains(d.Name))];
        }
        else if (caller is not null)
        {
            var result = await listing!.ListedAsync(caller, ours, ct);
            shown = result.IsSuccess ? [.. result.Value] : throw Refused(result.Error);
        }
        // No one, from a request that presented nothing and carries no signed-in user, where nothing lists by caller: every
        // tool, as it always was. Otherwise, a credential or a user mapped to no one included, none: each call would answer
        // unauthenticated.
        else if (listing is { ByCaller: false } && selection is not { Outcome: SelectionOutcome.Proven or SelectionOutcome.App }
            && request.User?.Identities.Any(i => i.IsAuthenticated) != true)
        {
            shown = [.. ours];
        }
        listed.Tools = [.. listed.Tools.Where(t => !tools.TryGetValue(t.Name, out var tool) || shown.Contains(tool.Descriptor))
            .Select(t => caller is IParentDelegatePrincipal && tools.TryGetValue(t.Name, out var tool) ? tool.Connected(t) : t)];
        // Absent, a scope reads as public, which a shared gateway may answer to every caller.
        listed.CacheScope = CacheScope.Private;
        return listed;
    }

    /// <summary>The operations a <c>GET /ops</c> answer names: the name alone, which every Host version answers alike.</summary>
    private static HashSet<string> Listed(JsonElement answer)
    {
        if (answer.ValueKind == JsonValueKind.Array && answer.EnumerateArray().All(o =>
                o.ValueKind == JsonValueKind.Object && o.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String))
        {
            return answer.EnumerateArray().Select(o => o.GetProperty("name").GetString()!).ToHashSet(StringComparer.Ordinal);
        }
        // The app's own List answering something else: never read as every tool, nor as none.
        throw new InvalidOperationException("LeveeMcpOptions.List answered something other than GET /ops' answer. Fix: hand back its body as it came, an array of operations, each with its name.");
    }

    /// <summary>
    /// A listing refused as a JSON-RPC error. The caller's own refusal is coded as its HTTP status, an application-defined code
    /// clear of the range JSON-RPC and MCP reserve; the server's failure is an internal error.
    /// </summary>
    private static McpProtocolException Refused(Error error)
    {
        var problem = ProblemView.From(error, Activity.Current?.TraceId.ToHexString() ?? ActivityTraceId.CreateRandom().ToHexString());
        return new(JsonSerializer.Serialize(problem, LeveeJson.Options), problem.Status < 500 ? (McpErrorCode)problem.Status : McpErrorCode.InternalError);
    }

    private static readonly Action<Microsoft.Extensions.Logging.ILogger, string, Exception?> RenderFailedMessage =
        Microsoft.Extensions.Logging.LoggerMessage.Define<string>(Microsoft.Extensions.Logging.LogLevel.Error, new(1, "RenderFailed"),
            "Rendering {Operation}'s result failed; answered as JSON");

    private static readonly Action<Microsoft.Extensions.Logging.ILogger, string, Exception?> PrincipalRefusedMessage =
        Microsoft.Extensions.Logging.LoggerMessage.Define<string>(Microsoft.Extensions.Logging.LogLevel.Error, new(3, "PrincipalRefused"),
            "The Host's principal was refused; answered internal ({Trace})");

    private static readonly Action<Microsoft.Extensions.Logging.ILogger, string, Exception?> IdentifyFailedMessage =
        Microsoft.Extensions.Logging.LoggerMessage.Define<string>(Microsoft.Extensions.Logging.LogLevel.Warning, new(2, "IdentifyFailed"),
            "Confirming the caller of {Operation} failed");

    private static void RenderFailed(Microsoft.Extensions.Logging.ILogger log, Exception e, string operation) => RenderFailedMessage(log, operation, e);

    private static Func<string, JsonElement, CancellationToken, Task<Result<JsonElement>>> InProcess(Projected projected, Principal? caller)
    {
        var dispatcher = projected.View.Services?.GetRequiredService<Dispatcher>()
            ?? throw new InvalidOperationException("The MCP server has no services to find Levee's dispatcher in.");
        return (name, input, ct) => caller is null
            ? Task.FromResult<Result<JsonElement>>(Error.Unauthenticated(LeveeStaffCredential.Refused(projected.View.User) ?? "Sign in first."))
            : dispatcher.SendFromClientAsync(Entry.Mcp, name, input, caller, ct);
    }

    /// <summary>The call itself: the arguments, bound inputs over them, as the operation's input; the result or the problem as the answer.</summary>
    internal async Task<CallToolResult> CallAsync(Func<string, JsonElement, CancellationToken, Task<Result<JsonElement>>> send,
        IDictionary<string, JsonElement>? arguments, IReadOnlyDictionary<string, JsonElement>? bound, CancellationToken ct,
        Microsoft.Extensions.Logging.ILogger? log = null, Principal? caller = null)
    {
        // A bound input is the server's alone: whatever the model sent for it is dropped, and the server must supply it.
        var input = OperationTools.Arguments(arguments, mcp.BoundInputs, _inputs, bound,
            name => $"Bind supplied no {name} for {descriptor.Name}: every bound input is the server's to fill.");
        var result = await send(descriptor.Name, Filled(input, caller), ct);
        if (!result.IsSuccess)
        {
            return Failed(result.Error);
        }
        // After the commit: a Render that fails is the server's bug, and the result still goes back, as JSON.
        IList<ContentBlock>? rendered = null;
        try
        {
            rendered = mcp.Render?.Invoke(descriptor, result.Value);
        }
        catch (Exception e)
        {
            if (log is not null)
            {
                RenderFailed(log, e, descriptor.Name);
            }
        }
        if (rendered is not null)
        {
            return new CallToolResult { Content = rendered };
        }
        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = result.Value.GetRawText() }],
            StructuredContent = result.Value.ValueKind == JsonValueKind.Object ? result.Value : null,
        };
    }

    private static CallToolResult Failed(Error error) => new()
    {
        IsError = true,
        Content =
        [
            new TextContentBlock
            {
                Text = JsonSerializer.Serialize(ProblemView.From(error, Activity.Current?.TraceId.ToHexString() ?? ActivityTraceId.CreateRandom().ToHexString()), LeveeJson.Options),
            },
        ],
    };
}

/// <summary>
/// A message as the app's delegates read it: the selection Levee made of the HTTP request it came on, and a request of its
/// own whose user is that selection's alone (a detached message, so nothing the delegates set reaches the one the server
/// holds). Where it came on no HTTP request of this Host, the message as it is, mapped as it always has.
/// </summary>
internal sealed class Projected
{
    private Projected(EvidenceSelection? selection, RequestContext<CallToolRequestParams> view) => (Selection, View) = (selection, view);

    public EvidenceSelection? Selection { get; }

    public RequestContext<CallToolRequestParams> View { get; }

    private ClaimsPrincipal? Handed => View.User;

    public static async Task<Projected> OfAsync(RequestContext<CallToolRequestParams> request) =>
        Of(request, request.Services?.GetService<IRequestCredential>() is { } credential && request.Services is { } services
            ? await credential.SelectAsync(services, request.User is not null) : null);

    public static Projected Of(RequestContext<CallToolRequestParams> request, EvidenceSelection? selection)
    {
        if (selection is null || selection.Stops)
        {
            return new(selection, request);
        }
        var message = request.JsonRpcRequest;
        var context = message.Context;
        var detached = new JsonRpcRequest
        {
            Id = message.Id,
            Method = message.Method,
            Params = message.Params,
            Context = new JsonRpcMessageContext
            {
                RelatedTransport = context?.RelatedTransport,
                ExecutionContext = context?.ExecutionContext,
                Items = context?.Items,
                User = selection.Outcome == SelectionOutcome.None ? null : selection.User(),
            },
        };
        return new(selection, new RequestContext<CallToolRequestParams>(request.Server, detached, request.Params!)
        {
            Services = request.Services,
            MatchedPrimitive = request.MatchedPrimitive,
        });
    }

    /// <summary>The app's delegate run on the view; under a selection, with it current and its output held to its credential.</summary>
    public async ValueTask<Principal?> MapAsync(Func<RequestContext<CallToolRequestParams>, ValueTask<Principal?>> principal) =>
        Selection is null ? await principal(View)
        : Selection.Stops ? null
        : await new CredentialMapping(Selection, Handed).RunAsync(() => principal(View));
}
