using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// A feed: an app's table read in pages past a <see cref="FeedCursor"/>, in the order of the transaction that inserted each
/// row, then its key, and only below the oldest transaction still running, as a drain reads the audit. A transaction that
/// took a lower key and commits later is read once it has, never skipped. No order of commit is promised.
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
        return (Task<FeedPage<T>>)Feeds.PageMethod.MakeGenericMethod(typeof(T), key.ClrType).Invoke(null, [query, key, cursor, take, ct])!;
    }
}

internal static class Feeds
{
    public const string Column = "levee_txid";

    public const string Annotation = "Levee:Feed";

    public static readonly MethodInfo HorizonMethod = typeof(Feeds).GetMethod(nameof(Horizon), BindingFlags.Static | BindingFlags.NonPublic)!;

    public static readonly MethodInfo PageMethod = typeof(Feeds).GetMethod(nameof(PageAsync), BindingFlags.Static | BindingFlags.NonPublic)!;

    // Never written as a value: only named, as pg_current_snapshot()'s, so the tree is typed throughout.
    public static readonly RelationalTypeMapping Snapshot = new StringTypeMapping("pg_snapshot", System.Data.DbType.String);

    private static readonly HashSet<MethodInfo> Kept =
    [
        .. typeof(EntityFrameworkQueryableExtensions).GetMethods().Where(m => m.Name is nameof(EntityFrameworkQueryableExtensions.AsNoTracking)
            or nameof(EntityFrameworkQueryableExtensions.AsTracking) or nameof(EntityFrameworkQueryableExtensions.TagWith)),
    ];

    /// <summary>The oldest transaction still running: every one below it has committed or rolled back, so no row is still to come below it.</summary>
    private static ulong Horizon() => throw new InvalidOperationException("Only translated into SQL.");

    private static readonly Type[] Keys = [typeof(Guid), typeof(string), typeof(short), typeof(int), typeof(long)];

    /// <summary>The key of the feed <paramref name="query"/> reads, refused unless it's the set of a feed with only filters on it.</summary>
    public static IProperty Of<T>(IQueryable<T> query)
    {
        var expression = query.Expression;
        while (expression is MethodCallExpression call)
        {
            var method = call.Method.IsGenericMethod ? call.Method.GetGenericMethodDefinition() : call.Method;
            var filter = method.DeclaringType == typeof(Queryable) && method.Name == nameof(Queryable.Where)
                && call.Arguments[1] is UnaryExpression { Operand: LambdaExpression { Parameters.Count: 1 } };
            if (!filter && !Kept.Contains(method))
            {
                throw new InvalidOperationException(FeedChecks.FeedQueryShape.Format(typeof(T).Name, call.Method.Name));
            }
            expression = call.Arguments[0];
        }
        // Exactly the set's own root: a subclass (FromSql's) reads whatever its SQL joins.
        if (expression is not EntityQueryRootExpression root || root.GetType() != typeof(EntityQueryRootExpression) || root.EntityType.ClrType != typeof(T))
        {
            var what = expression.NodeType == ExpressionType.Extension ? expression.GetType().Name : expression.NodeType.ToString();
            throw new InvalidOperationException(FeedChecks.FeedQueryShape.Format(typeof(T).Name, what));
        }
        if (root.EntityType.FindAnnotation(Annotation) is null)
        {
            throw new InvalidOperationException(FeedChecks.NotAFeed.Format(typeof(T).Name));
        }
        var key = root.EntityType.FindPrimaryKey()!.Properties[0];
        return Keys.Contains(Stored(key)) ? key : throw new InvalidOperationException(FeedChecks.FeedUnkeyed.Format(typeof(T).Name));
    }

    private static async Task<FeedPage<T>> PageAsync<T, TKey>(IQueryable<T> query, IProperty key, FeedCursor cursor, int take, CancellationToken ct)
        where T : class
    {
        var name = key.Name;
        if (cursor.Key is { } text)
        {
            var (transaction, after) = (cursor.Transaction, (TKey)(Parse(key, text)
                ?? throw new ArgumentException(FeedChecks.CursorOfAnotherFeed.Format(key.DeclaringType.ClrType.Name, Stored(key).Name), nameof(cursor))));
            query = query.Where(e => EF.Functions.GreaterThan(
                ValueTuple.Create(EF.Property<ulong>(e, Column), EF.Property<TKey>(e, name)),
                ValueTuple.Create(transaction, after)));
        }
        var rows = await query
            .Where(e => EF.Property<ulong>(e, Column) < Horizon())
            .OrderBy(e => EF.Property<ulong>(e, Column)).ThenBy(e => EF.Property<TKey>(e, name))
            .Take(take)
            .Select(e => new Row<T, TKey>(e, EF.Property<ulong>(e, Column), EF.Property<TKey>(e, name)))
            .ToListAsync(ct);
        return new FeedPage<T>(
            [.. rows.Select(r => r.Value)],
            rows.Count == 0 ? cursor : new FeedCursor(rows[^1].Transaction, Format(key, rows[^1].Key!)));
    }

    private sealed record Row<T, TKey>(T Value, ulong Transaction, TKey Key);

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

    public static readonly RunTimeCheck CursorOfAnotherFeed = new(Area,
        "The cursor isn't one of {0}'s pages: its key isn't a {1}. Fix: hand AfterAsync the Next of {0}'s last page, or FeedCursor.Start.");

    public static readonly StartupCheck FeedUnheld = new(Area,
        "A feed's table isn't held as Levee holds it, so an insert could carry an old transaction and sit behind a cursor for good: {0}. "
        + "Fix: EnableFeed(\"<your_table>\", \"<YourKey>\") in the migration that adds the table's levee_txid, after the column: it makes the triggers.");
}
