using Microsoft.EntityFrameworkCore;

namespace Levee.EntityFrameworkCore;

/// <summary>One audited operation: who, what, where, with its input as the audit keeps it (secrets redacted). Append-only.</summary>
public sealed class LeveeAuditRecord
{
    public required Guid Id { get; init; }
    public required DateTimeOffset At { get; init; }
    public string? Scope { get; init; }
    public required string Subject { get; init; }
    public required string Operation { get; init; }
    public required string Input { get; init; }

    /// <summary>What the write answered, redacted as its input is; null in a record from before 0.0.1-alpha.5.</summary>
    public string? Result { get; init; }

    /// <summary><c>user</c>, <c>anonymous</c>, <c>system</c> or <c>operator</c>, as the principal declared (<see cref="Principal.Kind"/>).</summary>
    public string? SubjectKind { get; init; }

    /// <summary>The entry point that sent it: <c>http</c>, <c>mcp</c>, <c>assistant</c>, <c>job</c>, <c>process</c>, <c>operation</c>, <c>app</c>.</summary>
    public string? Entry { get; init; }

    /// <summary>How the principal was established (<see cref="Principal.Credential"/>).</summary>
    public string? Credential { get; init; }

    /// <summary>The third-party client that acted for <see cref="Subject"/>, a member's delegate's or a staff connection's; null for anyone else.</summary>
    public string? Client { get; init; }

    public string? TraceId { get; init; }

    public string? AppVersion { get; init; }

    /// <summary>The product events its handler tracked, which commit with it.</summary>
    public string? Events { get; init; }
}

internal static class LeveeSchemaOfModel
{
    /// <summary>The schema Levee's objects are in: where the model maps the audit table, <c>public</c> unless the app moved it.</summary>
    public static string LeveeSchemaName(this DbContext db) => db.Model.FindEntityType(typeof(LeveeAuditRecord))?.GetSchema() ?? "public";
}
