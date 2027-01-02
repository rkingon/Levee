using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

public sealed partial class CodeRules
{
    // Statements that open, end or shape a transaction, at a statement's start once literals, comments and
    // dollar-quoted bodies are gone (a DO block's END, a CASE's END aren't).
    private static readonly Regex TransactionSql = new(
        @"(?:^|;)\s*(begin|commit|rollback|end|abort|start\s+transaction|savepoint|release|prepare\s+transaction|set\s+transaction|set\s+session\s+characteristics|set\s+(?:local\s+|session\s+)?role|reset\s+role|set\s+session\s+authorization)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex SqlNoise = new(@"\$[A-Za-z_]*\$.*?\$[A-Za-z_]*\$|'(?:[^']|'')*'|--[^\n]*|/\*.*?\*/",
        RegexOptions.Singleline | RegexOptions.CultureInvariant);

    /// <summary>The SQL a constant or interpolated string carries, its holes left out.</summary>
    private static string? Sql(IOperation value) => value switch
    {
        { ConstantValue: { HasValue: true, Value: string text } } => text,
        IInterpolatedStringOperation interpolated => string.Concat(interpolated.Parts.OfType<IInterpolatedStringTextOperation>()
            .Select(p => p.Text.ConstantValue.Value as string)),
        IConversionOperation conversion => Sql(conversion.Operand),
        _ => null,
    };

    private static string? TransactionStatement(string sql) =>
        TransactionSql.Match(SqlNoise.Replace(sql, " ")) is { Success: true } m ? m.Groups[1].Value.ToLowerInvariant() : null;

    private static void OnSqlText(OperationAnalysisContext context)
    {
        var assignment = (ISimpleAssignmentOperation)context.Operation;
        if (assignment.Target is IPropertyReferenceOperation { Property.Name: "CommandText" } && Sql(assignment.Value) is { } sql
            && TransactionStatement(sql) is { } statement)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.Transaction, assignment.Syntax.GetLocation(), $"SQL '{statement}'"));
        }
    }

    /// <summary>SQL handed to EF (<c>ExecuteSqlRaw</c>, <c>FromSql</c>), a command or Dapper, by its parameter's name.</summary>
    private static void OnSqlCall(OperationAnalysisContext context)
    {
        var (name, arguments) = context.Operation switch
        {
            IInvocationOperation i => (i.TargetMethod.Name, i.Arguments),
            IObjectCreationOperation o => (o.Constructor?.ContainingType.Name ?? "", o.Arguments),
            _ => ("", ImmutableArray<IArgumentOperation>.Empty),
        };
        foreach (var argument in arguments.Where(a => a.Parameter?.Name is "sql" or "commandText" or "cmdText" or "command"))
        {
            if (Sql(argument.Value) is { } sql && TransactionStatement(sql) is { } statement)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.Transaction, argument.Syntax.GetLocation(), $"{name} running '{statement}'"));
                return;
            }
        }
    }

    /// <summary>
    /// SQL that sets the settings row-level security trusts (<c>levee.scope</c>, <c>levee.platform</c>, <c>levee.parent</c>, and the
    /// caller a job is held to: <c>levee.subject</c>, <c>levee.system</c>, <c>levee.caller_scope</c>, <c>levee.caller_holder</c>) or what marks a transaction
    /// Levee's own for a job's end (<c>levee.job_end</c>) or a vendor's delivery (<c>levee.inbound</c>), pins or holds a parent, claims across a parent's partitions, or writes
    /// the audit, an idempotency key, a job's end, a billed send's record or an OAuth grant's ledger by hand: however the string is put together (a literal, a concatenation, an interpolation, SQL's own
    /// concatenation), it would move the operation into another tenant's rows, or forge its record. Reading them is fine, and so
    /// is text that names them without being SQL (a message). A setting's bare name is judged where it's used: by the SQL it's
    /// passed with.
    /// </summary>
    private static void OnScopeSetting(OperationAnalysisContext context)
    {
        var operation = context.Operation;
        // The whole string once, at its outermost piece.
        if (operation.Parent is IInterpolatedStringTextOperation or IInterpolationOperation or IInterpolatedStringOperation
            || operation.Parent is IBinaryOperation { OperatorKind: BinaryOperatorKind.Add, Type.SpecialType: SpecialType.System_String }
            || operation.Parent?.ConstantValue is { HasValue: true, Value: string }
            || Flatten(operation) is not { } text)
        {
            return;
        }
        // A migration's SQL, handed to EF's builder, runs as the owner at migrate, never inside an operation: it may backfill
        // the audit. The rest of a migration class (a helper, a constant, a string it keeps) is held like any other code.
        if (InMigration(context.ContainingSymbol) && ToMigrationBuilder(operation))
        {
            return;
        }
        var flat = Flat(text);
        var names = flat.Contains("levee.scope") || flat.Contains("levee.plat") || flat.Contains("leveescope") || flat.Contains("leveeplatform")
            || flat.Contains("levee.subject") || flat.Contains("levee.system") || flat.Contains("levee.caller") || flat.Contains("levee.parent")
            || flat.Contains("levee.job") || flat.Contains("levee.inbound") || flat.Contains("levee.member") || flat.Contains("levee.joining")
            || flat.Contains("levee.holder") || flat.Contains("leveeholder") || flat.Contains("levee.admin")
            || flat.Contains("levee.ends") || flat.Contains("levee.beside")
            || flat.Contains("levee." + Hole);
        var refused = (names && Sets(text)) || CallsLevee(text) || CallsAdmin(text)
            || PgSettingsWrite.IsMatch(SqlComment.Replace(text, " "))
            || (flat is "levee.scope" or "levee.platform" or "levee.subject" or "levee.system" or "levee.caller_scope" or "levee.caller_holder" or "levee.caller_parent" or "levee.parent" or "levee.parent_member" or "levee.parent_write" or "levee.job_end"
                or "levee.inbound" or "levee.member" or "levee.membered" or "levee.joining" or "levee.job_bound" or "levee.holder" or "levee.holders" or "levee.admin"
                or "levee.ends" or "levee.beside_of"
                && !ReadOnly(operation));
        if (refused)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.ScopeSetting, operation.Syntax.GetLocation()));
        }
        // Levee's channel delivers by the scope its payload names: a NOTIFY on it from the app's SQL names any scope it likes.
        else if (flat.Contains("levee_signals"))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.SignalByHand, operation.Syntax.GetLocation()));
        }
        // The database holds a cancel to the transaction's scope; that it's a write's handler that cancels is the build's.
        else if (CallsCancel(text))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.CancelByHand, operation.Syntax.GetLocation()));
        }
        // Postgres holds no privilege on a channel: what keeps the app's SQL off Oxbow's is the build.
        else if (OxbowChannels.Any(flat.Contains) && (flat.Contains("notify") || flat.Contains("listen")))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.OxbowChannel, operation.Syntax.GetLocation()));
        }
    }

    private static readonly string[] OxbowChannels = ["oxbow_control", "oxbow_insert", "oxbow_leadership", "oxbow_sequence"];

    private static bool InMigration(ISymbol? symbol)
    {
        for (var type = symbol as INamedTypeSymbol ?? symbol?.ContainingType; type is not null; type = type.BaseType)
        {
            if (type.ToDisplayString() == "Microsoft.EntityFrameworkCore.Migrations.Migration")
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>The string is an argument, as written, to one of EF's <c>MigrationBuilder</c> methods (<c>Sql</c>, a column's <c>defaultValueSql</c>).</summary>
    private static bool ToMigrationBuilder(IOperation text)
    {
        var at = text.Parent;
        while (at is IConversionOperation)
        {
            at = at.Parent;
        }
        return at is IArgumentOperation { Parent: IInvocationOperation call }
            && Derives(call.TargetMethod.ContainingType, "Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder");
    }

    private const char Hole = '\u0001';

    /// <summary>A string's text, each piece that isn't a constant a <see cref="Hole"/>.</summary>
    private static string? Flatten(IOperation value) => value switch
    {
        { ConstantValue: { HasValue: true, Value: string text } } => text,
        IInterpolatedStringOperation interpolated => string.Concat(interpolated.Parts.Select(p => p switch
        {
            IInterpolatedStringTextOperation t => t.Text.ConstantValue.Value as string,
            IInterpolationOperation i => Flatten(i.Expression) ?? Hole.ToString(),
            _ => Hole.ToString(),
        })),
        IBinaryOperation { OperatorKind: BinaryOperatorKind.Add, Type.SpecialType: SpecialType.System_String } b =>
            (Flatten(b.LeftOperand) ?? Hole.ToString()) + (Flatten(b.RightOperand) ?? Hole.ToString()),
        IConversionOperation conversion => Flatten(conversion.Operand),
        _ => null,
    };

    private static readonly Regex SqlComment = new(@"--[^\n]*|/\*.*?\*/", RegexOptions.Singleline | RegexOptions.CultureInvariant);

    private static string Flat(string text) =>
        new(SqlComment.Replace(text, " ").ToLowerInvariant().Where(c => !char.IsWhiteSpace(c) && c is not ('\'' or '"' or ',' or '|' or '(' or ')' or '+')).ToArray());

    private static bool Sets(string text)
    {
        var clean = SqlComment.Replace(text, " ");
        return Flat(clean).Contains("set_config") || SettingStatement.IsMatch(clean.Replace("\"", "").Replace("'", ""));
    }

    /// <summary>
    /// A statement that calls one of the functions the runtime role writes the audit, a key or a job's end through, however its name is
    /// put together: what can do harm is the call, since the role holds no privilege on the tables themselves. SQL is text
    /// that begins as a statement does (a query, a CTE, a write, a DO block, a <c>VALUES</c>), wherever it's written (a helper's, a
    /// constant); a message that names one, as a call or not, doesn't begin that way.
    /// </summary>
    private static bool CallsLevee(string text)
    {
        var clean = SqlComment.Replace(text, " ");
        return (Statement.IsMatch(clean) || ValuesStatement.IsMatch(clean))
            && LeveeCall.IsMatch(new string(clean.ToLowerInvariant().Where(c => !char.IsWhiteSpace(c) && c is not ('\'' or '"' or '|' or '+')).ToArray()));
    }

    /// <summary>
    /// A statement calling Levee's cancel of a job, at whatever table prefix, written in or put in by a hole
    /// (<c>levee_{prefix}cancel_job(</c>), and in a <c>VALUES</c> as in a query.
    /// </summary>
    private static bool CallsCancel(string text)
    {
        var clean = SqlComment.Replace(text, " ");
        return (Statement.IsMatch(clean) || ValuesStatement.IsMatch(clean))
            && CancelCall.IsMatch(new string(clean.ToLowerInvariant().Where(c => !char.IsWhiteSpace(c) && c is not ('\'' or '"' or '|' or '+')).ToArray()));
    }

    private static readonly Regex CancelCall = new("levee_[a-z0-9_" + Hole + "]*cancel_job\\(", RegexOptions.CultureInvariant);

    /// <summary>
    /// A statement calling one of staff's admin functions (the queue's, a module's), at whatever table prefix or schema, written in
    /// or put in by a hole: Levee's admin operations' alone, which mark their transaction as they call it.
    /// </summary>
    private static bool CallsAdmin(string text)
    {
        var clean = SqlComment.Replace(text, " ");
        return (Statement.IsMatch(clean) || ValuesStatement.IsMatch(clean))
            && AdminCall.IsMatch(new string(clean.ToLowerInvariant().Where(c => !char.IsWhiteSpace(c) && c is not ('\'' or '"' or '|' or '+')).ToArray()));
    }

    private static readonly Regex AdminCall = new("levee_[a-z0-9_" + Hole + "]*admin_[a-z_]+\\(", RegexOptions.CultureInvariant);

    private static readonly Regex ValuesStatement = new(@"^\s*values\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // A parent's pin, hold and claims set or write what the parent policies trust: the unit of work's and IPartitionClaims' alone.
    // A job's end is Levee's jobs' alone: a platform operation's SQL could otherwise end a job before it runs, or refuse its discard.
    // A vendor's delivery is Levee's inbox's alone: SQL of the app's could otherwise accept one no signature verified, or settle one unprocessed.
    // A membership, a partition's or a parent's, is the unit of work's pin and IMemberships' alone: SQL of the app's could otherwise
    // pin a member anywhere, grant a role no declaration names past the top role's hold, or list every parent from a partition's transaction. A tenant's role is
    // ITenantRoles' alone: SQL of the app's could otherwise define or widen one past its caller's words. An invitation is IInvitations' and a joining write's alone: SQL
    // of the app's could otherwise accept one for an address its caller never verified. A once marker is IExternalEffects' and
    // Levee.Http's alone: SQL of the app's could otherwise land, take over or settle one no read or operator spoke for. A webhook is
    // IWebhooks' and Levee's job's alone: SQL of the app's could otherwise claim, open or settle a tenant's delivery. A key, a
    // registered client and a receipt for one are IApiKeys', IRegisteredClients' and Levee's own alone: SQL of the app's could otherwise issue one beyond its caller's words.
    // A staff member's approval is Levee.Identity's alone: SQL of the app's could otherwise spend one on a write its handler never ran.
    // A kept answer's forget is Levee.Http's alone: SQL of the app's could otherwise forget answers no credential its operation loaded names.
    // A partition's fence and ending are the unit of work's and IMemberships' alone: SQL of the app's could otherwise end a partition
    // no write declared, or hold one from its ending.
    // An account's ending is ICallerAccount's alone: SQL of the app's could otherwise end an account its person never asked to end.
    private static readonly Regex LeveeCall = new(@"levee_(?:audit_write|idempotency_[a-z_]+|scope_parent_(?:pin|hold)[a-z_]*|partition_(?:claim|route)[a-z_]*|job_end_[a-z_]+|inbound_[a-z_]+|(?:parent_)?membership_[a-z_]+|tenant_role_[a-z_]+|parent_directory[a-z_]*|(?:parent_)?invitation_[a-z_]+|once_[a-z_]+|billed_send_[a-z_]+|usage_record[a-z_]*|oauth_[a-z_]+|webhook_[a-z_]+|api_key_[a-z_]+|registered_client_[a-z_]+|credential_(?:receipt|named)[a-z_]*|staff_approval_[a-z_]+|kept_(?:forget|refresh)|partition_(?:fence|end|unended|ended|disposition)[a-z_]*|subject_end|identity_account_end)\(",
        RegexOptions.CultureInvariant);

    // How a statement that calls a function begins: a query, a CTE, a write whose values or condition call it, or a DO block (whose body PERFORMs it).
    private static readonly Regex Statement = new(@"^\s*(?:(?:select|with|insert|update|delete|merge)\b|do\s*[$'])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // pg_settings is the view set_config writes through.
    private static readonly Regex PgSettingsWrite = new(@"\bupdate\s+(?:pg_catalog\s*\.\s*)?pg_settings\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// A bare setting name is allowed only where it's read: passed with SQL that reads it (<c>current_setting</c>) and sets
    /// nothing, or held in a <c>const</c> (judged at each use) or a local every use of which reads it.
    /// </summary>
    private static bool ReadOnly(IOperation name)
    {
        if (name.Parent is IFieldInitializerOperation { InitializedFields: var fields } && fields.All(f => f.IsConst))
        {
            return true;
        }
        if (name.Parent is IVariableInitializerOperation { Parent: IVariableDeclaratorOperation declarator })
        {
            if (declarator.Symbol.IsConst)
            {
                return true;
            }
            var root = name;
            while (root.Parent is not null)
            {
                root = root.Parent;
            }
            var uses = root.Descendants().OfType<ILocalReferenceOperation>().Where(r => SymbolEqualityComparer.Default.Equals(r.Local, declarator.Symbol)).ToList();
            return uses.Count > 0 && uses.All(ReadAtUse);
        }
        return ReadAtUse(name);
    }

    /// <summary>The name, or the string it's put in, is passed with SQL that reads a setting and sets none.</summary>
    private static bool ReadAtUse(IOperation name)
    {
        IOperation outer = name;
        while (outer.Parent is IBinaryOperation { OperatorKind: BinaryOperatorKind.Add } or IInterpolationOperation or IInterpolatedStringOperation or IConversionOperation)
        {
            outer = outer.Parent;
        }
        if (outer != name && Flatten(outer) is { } around && Reads(around))
        {
            return true;
        }
        for (var at = outer.Parent; at is not null and not IBlockOperation and not ISymbolInitializerOperation and not IVariableDeclarationGroupOperation; at = at.Parent)
        {
            var arguments = at switch
            {
                IInvocationOperation i => i.Arguments,
                IObjectCreationOperation o => o.Arguments,
                _ => default,
            };
            if (!arguments.IsDefault)
            {
                var sql = arguments.Where(a => a.Value != outer).Select(a => Flatten(a.Value)).OfType<string>().ToList();
                return sql.Any(Reads) && !sql.Any(Sets);
            }
        }
        return false;
    }

    private static bool Reads(string sql) => Flat(sql).Contains("current_setting") && !Sets(sql);

    // SET [LOCAL|SESSION] levee.…, or RESET levee.…, once quotes are gone ("levee"."scope").
    private static readonly Regex SettingStatement = new(@"(?:^|;)\s*(?:re)?set\s+(?:local\s+|session\s+)?levee\s*\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
