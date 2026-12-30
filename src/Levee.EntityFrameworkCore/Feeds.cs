using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// A feed: an app's table read in pages past a <see cref="FeedCursor"/>, in the order of the transaction that inserted each
/// row, then its key, and only below the oldest transaction still running. A transaction that took a lower key and commits
/// later is read once it has, never skipped. No order of commit is promised.
/// </summary>
public static class LeveeFeedExtensions
{
    /// <summary>
    /// Makes the entity's table a feed: a <c>levee_txid xid8</c> column (the rows already there get the migration's
    /// transaction) and an index on it and the key, both in the migration EF writes from the model. Its triggers are
    /// <see cref="LeveeMigrationBuilderExtensions.EnableFeed"/>'s, in that migration; the Host's start refuses a feed without them.
    /// The key is declared first, one column of a uuid, an integer or text, or a value converted to one.
    /// </summary>
    public static EntityTypeBuilder<T> HasFeed<T>(this EntityTypeBuilder<T> entity)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        var type = entity.Metadata;
        if (type.FindPrimaryKey()?.Properties is not [var key])
        {
            throw new InvalidOperationException(FeedChecks.FeedUnkeyed.Format(type.ClrType.Name));
        }
        type.SetAnnotation(Feeds.Annotation, true);
        entity.Property<ulong>(Feeds.Column)
            .HasColumnName(Feeds.Column)
            .HasColumnType("xid8")
            .HasDefaultValueSql("pg_current_xact_id()")
            .ValueGeneratedOnAdd();
        var column = type.FindProperty(Feeds.Column)!;
        column.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);
        column.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);
        entity.HasIndex(Feeds.Column, key.Name);
        if (type.Model.FindDbFunction(Feeds.HorizonMethod) is null)
        {
            var horizon = type.Model.AddDbFunction(Feeds.HorizonMethod);
            horizon.StoreType = "xid8";
            horizon.Translation = _ => new SqlFunctionExpression("pg_snapshot_xmin",
                [new SqlFunctionExpression("pg_current_snapshot", [], nullable: false, [], typeof(string), Feeds.Snapshot)],
                nullable: false, [false], typeof(ulong), typeMapping: null);
            var own = type.Model.AddDbFunction(Feeds.OwnMethod);
            own.StoreType = "xid8";
            // 0 is no transaction's, so the comparison holds whatever null semantics the app's context chose.
            own.Translation = _ => new SqlFunctionExpression("coalesce",
                [new SqlFunctionExpression("pg_current_xact_id_if_assigned", [], nullable: true, [], typeof(ulong), Feeds.Xid),
                    new SqlFragmentExpression("'0'::xid8")],
                nullable: false, [false, false], typeof(ulong), Feeds.Xid);
        }
        return entity;
    }

    /// <summary>
    /// The next page of the feed past <paramref name="cursor"/>: at most <paramref name="take"/> rows the query's filters keep,
    /// each one once, in the feed's order. A row is covered if it matches the filters from its insert through every page read
    /// after it: one that comes to match later (a status changed) can be behind the cursor already. A deleted row isn't read.
    /// Refused unless <typeparamref name="T"/> <see cref="HasFeed"/> and <paramref name="query"/> is its set with only
    /// <c>Where</c> (and <c>AsNoTracking</c>, <c>AsTracking</c> or <c>TagWith</c>) on it.
    /// </summary>
    public static Task<FeedPage<T>> AfterAsync<T>(this IQueryable<T> query, FeedCursor cursor, int take, CancellationToken ct)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(take);
        var key = Feeds.Of(query);
        // Read as nullable too: an empty page's one row is the left join's, its key null.
        var read = key.ClrType.IsValueType && Nullable.GetUnderlyingType(key.ClrType) is null ? typeof(Nullable<>).MakeGenericType(key.ClrType) : key.ClrType;
        return (Task<FeedPage<T>>)Feeds.PageMethod.MakeGenericMethod(typeof(T), key.ClrType, read).Invoke(null, [query, key, cursor, take, ct])!;
    }

    /// <summary>
    /// The cursor after exactly what's committed now, as the reader's snapshot sees it: a page past it hands every row
    /// committed after (a transaction running now included, however long it runs, and the reader's own uncommitted inserts),
    /// and none committed before, without reading them. In a read-only operation, now is its snapshot, taken by its first
    /// statement, so the cursor is after exactly what the rest of that read saw. Refused unless <typeparamref name="T"/>
    /// <see cref="HasFeed"/>.
    /// </summary>
    public static Task<FeedCursor> NowAsync<T>(this DbSet<T> feed, CancellationToken ct)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(feed);
        Feeds.Of(feed);
        return Feeds.NowAsync(feed.GetService<ICurrentDbContext>().Context, ct);
    }
}

internal static class Feeds
{
    public const string Column = "levee_txid";

    public const string Annotation = "Levee:Feed";

    public static readonly MethodInfo HorizonMethod = typeof(Feeds).GetMethod(nameof(Horizon), BindingFlags.Static | BindingFlags.NonPublic)!;

    public static readonly MethodInfo OwnMethod = typeof(Feeds).GetMethod(nameof(Own), BindingFlags.Static | BindingFlags.NonPublic)!;

    public static readonly MethodInfo PageMethod = typeof(Feeds).GetMethod(nameof(PageAsync), BindingFlags.Static | BindingFlags.NonPublic)!;

    // Never written as a value: only named, as pg_current_snapshot()'s, so the tree is typed throughout.
    public static readonly RelationalTypeMapping Snapshot = new StringTypeMapping("pg_snapshot", System.Data.DbType.String);

    // Likewise: a transaction's id, as levee_txid stores it.
    public static readonly RelationalTypeMapping Xid = new StringTypeMapping("xid8", System.Data.DbType.String);

    private static readonly HashSet<MethodInfo> Kept =
    [
        .. typeof(EntityFrameworkQueryableExtensions).GetMethods().Where(m => m.Name is nameof(EntityFrameworkQueryableExtensions.AsNoTracking)
            or nameof(EntityFrameworkQueryableExtensions.AsTracking) or nameof(EntityFrameworkQueryableExtensions.TagWith)),
    ];

    /// <summary>The oldest transaction still running: every one below it has committed or rolled back, so no row is still to come below it.</summary>
    private static ulong Horizon() => throw new InvalidOperationException("Only translated into SQL.");

    /// <summary>The reader's own transaction, 0 until it writes: rows it inserted are visible to it but not committed.</summary>
    private static ulong Own() => throw new InvalidOperationException("Only translated into SQL.");

    private static readonly Type[] Keys = [typeof(Guid), typeof(string), typeof(short), typeof(int), typeof(long)];

    /// <summary>The key of the feed <paramref name="query"/> reads, refused unless it's the set of a feed with only filters on it.</summary>
    public static IProperty Of<T>(IQueryable<T> query)
    {
        var root = RootOf(query, what => new InvalidOperationException(FeedChecks.FeedQueryShape.Format(typeof(T).Name, what)));
        if (root.EntityType.FindAnnotation(Annotation) is null)
        {
            throw new InvalidOperationException(FeedChecks.NotAFeed.Format(typeof(T).Name));
        }
        var key = root.EntityType.FindPrimaryKey()!.Properties[0];
        return Keys.Contains(Stored(key)) ? key : throw new InvalidOperationException(FeedChecks.FeedUnkeyed.Format(typeof(T).Name));
    }

    /// <summary>
    /// The entity set <paramref name="query"/> reads, refused (by <paramref name="refuse"/>, given what's in the way) unless it's
    /// that set with only filters on it (and what <paramref name="alsoKept"/> names): a feed's page and a search read each row
    /// of the set once, in an order of their own.
    /// </summary>
    public static EntityQueryRootExpression RootOf<T>(IQueryable<T> query, Func<string, Exception> refuse, IReadOnlySet<MethodInfo>? alsoKept = null)
    {
        var expression = query.Expression;
        while (expression is MethodCallExpression call)
        {
            var method = call.Method.IsGenericMethod ? call.Method.GetGenericMethodDefinition() : call.Method;
            var filter = method.DeclaringType == typeof(Queryable) && method.Name == nameof(Queryable.Where)
                && call.Arguments[1] is UnaryExpression { Operand: LambdaExpression { Parameters.Count: 1 } };
            if (!filter && !Kept.Contains(method) && alsoKept?.Contains(method) != true)
            {
                throw refuse(call.Method.Name);
            }
            expression = call.Arguments[0];
        }
        // Exactly the set's own root: a subclass (FromSql's) reads whatever its SQL joins.
        if (expression is not EntityQueryRootExpression root || root.GetType() != typeof(EntityQueryRootExpression) || root.EntityType.ClrType != typeof(T))
        {
            throw refuse(expression.NodeType == ExpressionType.Extension ? expression.GetType().Name : expression.NodeType.ToString());
        }
        return root;
    }

    private static async Task<FeedPage<T>> PageAsync<T, TKey, TRead>(IQueryable<T> query, IProperty key, FeedCursor cursor, int take, CancellationToken ct)
        where T : class
    {
        var name = key.Name;
        var past = Past<T, TKey>(query, key, cursor);
        // Every row past the cursor below the horizon is the page's to hand; what's at or above it and committed is waiting.
        // The reader's own inserts are visible to it, carrying its transaction, but aren't committed.
        var waiting = past.Where(e => EF.Property<ulong>(e, Column) >= Horizon() && EF.Property<ulong>(e, Column) != Own());
        // One statement, so the rows and what's waiting are of one snapshot and one horizon, in read committed too; left
        // joined to one row, so an empty page still answers what's waiting.
        var read = await past
            .Where(e => EF.Property<ulong>(e, Column) < Horizon())
            .OrderBy(e => EF.Property<ulong>(e, Column)).ThenBy(e => EF.Property<TKey>(e, name))
            .Take(take)
            .DefaultIfEmpty()
            .OrderBy(e => EF.Property<ulong>(e!, Column)).ThenBy(e => EF.Property<TKey>(e!, name))
            .Select(e => new Row<T>(e, (ulong?)EF.Property<ulong>(e!, Column), EF.Property<TRead>(e!, name), waiting.Any()))
            .ToListAsync(ct);
        var rows = read.Where(r => r.Value is not null).ToList();
        var next = rows.Count == 0 ? cursor : After(cursor, rows[^1].Transaction!.Value, Format(key, rows[^1].Key!));
        // What's held back shows once the older transaction ends, and one that rolls back moves no generation: a kept answer
        // would say Pending until it expired, to a reader told to ask again soon.
        if (read[0].Waiting)
        {
            Dispatcher.Running?.ReadsBeyondEveryPartition();
        }
        return new FeedPage<T>([.. rows.Select(r => r.Value!)], next, read[0].Waiting);
    }

    /// <summary>The rows of <paramref name="query"/> past <paramref name="cursor"/>: after its position, and, below a snapshot it was made in, only a transaction's then running.</summary>
    private static IQueryable<T> Past<T, TKey>(IQueryable<T> query, IProperty key, FeedCursor cursor)
        where T : class
    {
        var name = key.Name;
        var transaction = cursor.Transaction;
        if (cursor.Key is { } text)
        {
            var after = (TKey)(Parse(key, text)
                ?? throw new ArgumentException(FeedChecks.CursorOfAnotherFeed.Format(key.DeclaringType.ClrType.Name, Stored(key).Name), nameof(cursor)));
            query = query.Where(e => EF.Functions.GreaterThan(
                ValueTuple.Create(EF.Property<ulong>(e, Column), EF.Property<TKey>(e, name)),
                ValueTuple.Create(transaction, after)));
        }
        else if (transaction > 0)
        {
            query = query.Where(e => EF.Property<ulong>(e, Column) >= transaction);
        }
        if (cursor.Until != 0)
        {
            var until = cursor.Until;
            var running = cursor.Running.ToArray();
            query = query.Where(e => EF.Property<ulong>(e, Column) >= until || running.Contains(EF.Property<ulong>(e, Column)));
        }
        return query;
    }

    /// <summary>
    /// The cursor past a page whose last row is <paramref name="key"/> of <paramref name="transaction"/>: a snapshot it was made
    /// in kept while a transaction running then is still to come (its own rows past the key among them), and otherwise the
    /// later of the row and the snapshot's end.
    /// </summary>
    private static FeedCursor After(FeedCursor cursor, ulong transaction, string key)
    {
        if (cursor.Until == 0)
        {
            return new FeedCursor(transaction, key);
        }
        var running = cursor.Running.Where(r => r >= transaction).ToArray();
        return running.Length > 0 ? new FeedCursor(transaction, key, cursor.Until, running)
            : transaction >= cursor.Until ? new FeedCursor(transaction, key)
            : new FeedCursor(cursor.Until, null);
    }

    /// <summary>
    /// The cursor at the reader's snapshot: its end, and what was running below it, the reader's own transaction among them,
    /// which Postgres leaves out of a snapshot's running ones, though its rows aren't committed.
    /// </summary>
    public static async Task<FeedCursor> NowAsync(DbContext db, CancellationToken ct) => Now((await db.Database.SqlQueryRaw<string>(
        "select pg_is_in_recovery()::text || '/' || pg_current_snapshot()::text || '/' || coalesce(pg_current_xact_id_if_assigned()::text, '') as \"Value\"")
        .ToListAsync(ct)).Single());

    /// <summary>The cursor <paramref name="now"/> says: whether the server is a standby, its snapshot (xmin:xmax:running,...), then the reader's own transaction, empty until it writes.</summary>
    internal static FeedCursor Now(string now)
    {
        var (recovering, snapshot, own) = (now.Split('/')[0], now.Split('/')[1].Split(':'), now.Split('/')[2]);
        // A standby's snapshot names none of what's running, so a transaction open there would be passed for good.
        if (recovering == "true")
        {
            throw new InvalidOperationException(FeedChecks.NowOnStandby.Format());
        }
        var until = ulong.Parse(snapshot[1], CultureInfo.InvariantCulture);
        var running = snapshot[2].Split(',', StringSplitOptions.RemoveEmptyEntries).Append(own).Where(r => r.Length > 0)
            .Select(r => ulong.Parse(r, CultureInfo.InvariantCulture)).Where(r => r < until).Order().ToArray();
        return running.Length == 0 ? new FeedCursor(until, null) : new FeedCursor(running[0], null, until, running);
    }

    private sealed record Row<T>(T? Value, ulong? Transaction, object? Key, bool Waiting);

    private static ValueConverter? Converter(IProperty key) => key.GetValueConverter() ?? key.GetTypeMapping().Converter;

    private static Type Stored(IProperty key) => Converter(key)?.ProviderClrType ?? key.ClrType;

    /// <summary>The key as its column stores it, so a typed id's cursor is the uuid or number, not the type.</summary>
    private static string Format(IProperty key, object value) => (Converter(key)?.ConvertToProvider(value) ?? value) switch
    {
        Guid id => id.ToString("D"),
        string text => text,
        var number => ((IFormattable)number).ToString(null, CultureInfo.InvariantCulture),
    };

    /// <summary>The key a cursor's text names, as the model reads it; null when it's another feed's.</summary>
    private static object? Parse(IProperty key, string text)
    {
        var stored = Stored(key);
        object? value = stored == typeof(Guid) ? (Guid.TryParseExact(text, "D", out var id) ? id : null)
            : stored == typeof(string) ? text
            : stored == typeof(short) ? (short.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var s) ? s : null)
            : stored == typeof(int) ? (int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i) ? i : null)
            : long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l) ? l : null;
        return value is null ? null : Converter(key)?.ConvertFromProvider(value) ?? value;
    }
}

/// <summary>What a feed refuses as it's declared and read.</summary>
internal static class FeedChecks
{
    private const string Area = "Postgres";

    public static readonly RunTimeCheck FeedUnkeyed = new(Area,
        "{0} is made a feed, but isn't keyed by one column of a uuid, an integer or text, so a cursor can't name the row it's past. "
        + "Fix: declare its key first, one column (e.HasKey(x => x.Id)), then e.HasFeed(); a typed id is converted to one (HasConversion(id => id.Value, value => new <YourId>(value))).");

    public static readonly RunTimeCheck NotAFeed = new(Area,
        "{0} isn't a feed, so a page past a cursor could skip a row whose transaction commits after a later one's. "
        + "Fix: e.HasFeed() in the context's model for {0}, and EnableFeed(\"<your_table>\", \"<YourKey>\") in the migration EF writes for it.");

    public static readonly RunTimeCheck FeedQueryShape = new(Area,
        "A page of {0}'s feed was asked of a query with {1} on it: only the set's own rows, filtered, are read once each in the feed's order "
        + "(a join or SelectMany can repeat a row, a projection or GroupBy loses its key, an order or a Take is the feed's). "
        + "Fix: <yourContext>.Set<{0}>().Where(x => <yourCondition>).AfterAsync(<yourCursor>, <yourTake>, ct), and map or join what it answers after.");

    public static readonly RunTimeCheck NowOnStandby = new(Area,
        "A feed's cursor at now was asked of a standby, whose snapshot doesn't say which transactions are still running, so one "
        + "open as it was made could be passed for good. Fix: ask <yourSet>.NowAsync(ct) on a connection to the primary, as the "
        + "operation's own unit of work has.");

    public static readonly RunTimeCheck CursorOfAnotherFeed = new(Area,
        "The cursor isn't one of {0}'s pages: its key isn't a {1}. Fix: hand AfterAsync the Next of {0}'s last page, or FeedCursor.Start.");

    public static readonly StartupCheck FeedUnheld = new(Area,
        "A feed's table isn't held as Levee holds it, so an insert could carry an old transaction and sit behind a cursor for good: {0}. "
        + "Fix: EnableFeed(\"<your_table>\", \"<YourKey>\") in the migration that adds the table's levee_txid, after the column: it makes the triggers.");
}
