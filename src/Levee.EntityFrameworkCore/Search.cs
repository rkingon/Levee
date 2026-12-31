using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Levee.EntityFrameworkCore;

/// <summary>How many mistakes a searched word forgives. A word with a digit in it, of any script, is never forgiven one.</summary>
public enum SearchTypos
{
    /// <summary>None in a word of one or two letters, one in three to five, two beyond.</summary>
    Forgiven,

    /// <summary>None up to four letters, one in five to eight, two beyond.</summary>
    Fewer,

    /// <summary>None: a word matches as written, as a prefix (the last), inside another, or typed together or apart.</summary>
    None,
}

/// <summary>
/// What a record search reads of an entity's row (<see cref="LeveeSearchExtensions.HasSearch"/>): its words, forgiven typos
/// and matched in any order across fields, and its identifiers, each matched whole by its own normalisation, never fuzzily.
/// </summary>
public sealed class SearchBuilder<T>
    where T : class
{
    private readonly EntityTypeBuilder<T> _entity;

    internal SearchBuilder(EntityTypeBuilder<T> entity) => _entity = entity;

    internal List<SearchField> Fields { get; } = [];

    internal SearchTypos Strictness { get; private set; }

    /// <summary>
    /// Fields searched by their words: case, accents and punctuation ignored, typos forgiven, the last word a prefix. A field is
    /// text, or a whole number (a model year, a stock number) read as its digits.
    /// </summary>
    public SearchBuilder<T> Words(params Expression<Func<T, object?>>[] fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        foreach (var field in fields)
        {
            Add(SearchKind.Words, field);
        }
        return this;
    }

    /// <summary>An email address, matched whole, its case ignored; a <c>+</c> or a <c>.</c> stays part of it.</summary>
    public SearchBuilder<T> Email(Expression<Func<T, object?>> field) => Add(SearchKind.Email, field);

    /// <summary>
    /// An email address, matched whole, and, with <paramref name="nameAsWords"/>, the part before its <c>@</c> searched as words too
    /// (<c>maria.garcia370@example.com</c> found by <c>maria.garcia</c>, <c>maria</c> or <c>garcia</c>, never by <c>example</c>): cut at
    /// a <c>+</c> tag, none without an <c>@</c>. The field isn't named in <see cref="Words"/> as well.
    /// </summary>
    public SearchBuilder<T> Email(Expression<Func<T, object?>> field, bool nameAsWords)
    {
        Add(SearchKind.Email, field);
        return nameAsWords ? Add(SearchKind.EmailName, field) : this;
    }

    /// <summary>
    /// A phone number, matched by its digits: whole, or, typed with 7 digits or more, as the end of the stored number
    /// (<c>(415) 555-0123</c> finds <c>+1 415 555 0123</c>), ranked below a whole match.
    /// </summary>
    public SearchBuilder<T> Phone(Expression<Func<T, object?>> field) => Add(SearchKind.Phone, field);

    /// <summary>A code (an order number, a plate), matched whole, its case, accents and punctuation ignored: <c>ord-0012</c> is <c>ORD0012</c>.</summary>
    public SearchBuilder<T> Code(Expression<Func<T, object?>> field) => Add(SearchKind.Code, field);

    /// <summary>How many mistakes a word forgives: <see cref="SearchTypos.Forgiven"/> unless set.</summary>
    public SearchBuilder<T> Typos(SearchTypos typos)
    {
        if (!Enum.IsDefined(typos))
        {
            throw new ArgumentOutOfRangeException(nameof(typos));
        }
        Strictness = typos;
        return this;
    }

    private SearchBuilder<T> Add(SearchKind kind, Expression<Func<T, object?>> field)
    {
        ArgumentNullException.ThrowIfNull(field);
        var path = Searches.PathOf(_entity, field, kind);
        // A field may be words and one identifier: each is stored and matched by its own normalisation. An email's name is its words.
        if (Fields.Any(f => f.Path == path && Searches.IsWords(f.Kind) == Searches.IsWords(kind)))
        {
            throw new InvalidOperationException(SearchChecks.FieldTwice.Format(typeof(T).Name, path));
        }
        Fields.Add(new SearchField(kind, path));
        return this;
    }
}

/// <summary>Record search: what an app's search box finds a record by, from whatever someone half remembers.</summary>
[Brief("A search box that finds a record from what someone half remembers (a name with a typo, the start of a word, an email or phone)",
    Shape = "e.HasSearch(s => s.Words(x => x.Name, x => x.Company).Email(x => x.Email).Phone(x => x.Phone)) in the model, on a table one scope's (HasScopeIsolation or EnableScopeIsolation); dotnet ef migrations add then writes migrationBuilder.EnableDeclaredSearch(TargetModel) into the migration's Up, which installs it (each table's isolation above it); the read: the entity's set, filtered, SearchAsync(text, take, SearchTypos.None, ct), then SearchAsync(text, take, ct) forgiving typos only where that found nothing, answering a SearchPage<T> best first whose Truncated says to narrow the search. Never ILIKE '%' || text || '%', pg_trgm on the table, or a normalised column of the app's own.",
    Index = "`HasSearch(...)` on the entity, `EnableDeclaredSearch(TargetModel)`, `query.SearchAsync(text, take, ct)`, or `SearchTypos.None` first",
    Doc = "docs/search.md#You write")]
public static class LeveeSearchExtensions
{
    /// <summary>
    /// Makes the entity's table searchable: Levee keeps its words and identifiers in tables of its own, out of the model, in
    /// step with every write in the writer's transaction, installed by <see cref="LeveeMigrationBuilderExtensions.EnableDeclaredSearch"/>,
    /// which <c>dotnet ef migrations add</c> writes into the Up of the migration after a search changes. The key, one column of
    /// a uuid, an integer or text (or a value converted to one), is declared first. A field is stored as text, or, as words, a whole number that isn't an enum's; a <c>[Secret]</c> one, or a member of a
    /// <c>[Secret]</c> complex value, is refused.
    /// </summary>
    public static EntityTypeBuilder<T> HasSearch<T>(this EntityTypeBuilder<T> entity, Action<SearchBuilder<T>> search)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(search);
        var type = entity.Metadata;
        if (type.FindPrimaryKey()?.Properties is not [var key] || !Searches.KeyTypes.ContainsKey(Searches.Stored(key)))
        {
            throw new InvalidOperationException(SearchChecks.SearchUnkeyed.Format(typeof(T).Name));
        }
        var builder = new SearchBuilder<T>(entity);
        search(builder);
        if (builder.Fields.Count == 0)
        {
            throw new InvalidOperationException(SearchChecks.NothingSearched.Format(typeof(T).Name));
        }
        type.SetAnnotation(Searches.Annotation, new SearchDefinition(builder.Strictness, builder.Fields).ToString());
        Searches.MapHits(type.Model, Searches.Stored(key));
        return entity;
    }

    /// <summary>
    /// A page of the records <paramref name="text"/> finds among those <paramref name="query"/>'s filters keep, best first: an
    /// identifier matched whole, then a phone's end, then by how its words match (each word of the text matched exactly, as the
    /// last word's prefix, inside a word, or with a typo as its table declares, in any order and across fields), then the highest key
    /// first in its column's own collation (newest first where keys are time-ordered); at most <paramref name="take"/> (1 to 100).
    /// The best thousand candidates are ranked, then, while the filters keep less than a page of them and more are left, the best
    /// 10,000 and the best 100,000, the page taken afresh from each in one statement; a page short of its take past those says
    /// <see cref="SearchPage{T}.Truncated"/>, and a full page never does. Then its rows are read by key through
    /// <paramref name="query"/> again, so its filters, tracking, tags and includes hold on what's returned, and a row deleted or no
    /// longer kept in between is left out, never returned as it was. Row-level security holds what's found and what's read. Refused unless
    /// <typeparamref name="T"/> <see cref="HasSearch"/> and <paramref name="query"/> is its set with only <c>Where</c> (and
    /// <c>AsNoTracking</c>, <c>AsTracking</c>, <c>IgnoreAutoIncludes</c> or <c>TagWith</c>) on it. A text holding a NUL, or past
    /// 256 characters or 8 words, is answered <c>input.invalid</c>.
    /// </summary>
    public static Task<SearchPage<T>> SearchAsync<T>(this IQueryable<T> query, string text, int take, CancellationToken ct)
        where T : class =>
        Search(query, text, take, null, ct);

    /// <summary>
    /// The same search, forgiving no more typos than <paramref name="typos"/>: the stricter of it and the table's declared
    /// <see cref="SearchBuilder{T}.Typos"/>, so a call never loosens the declaration. <see cref="SearchTypos.None"/> finds a word
    /// only as typed (whole, as the last word's prefix, or inside another): the usual read searches with it first, and again
    /// forgiving typos only where that found nothing, so a near word never ranks among the words typed.
    /// </summary>
    public static Task<SearchPage<T>> SearchAsync<T>(this IQueryable<T> query, string text, int take, SearchTypos typos, CancellationToken ct)
        where T : class
    {
        if (!Enum.IsDefined(typos))
        {
            throw new ArgumentOutOfRangeException(nameof(typos));
        }
        return Search(query, text, take, typos, ct);
    }

    private static Task<SearchPage<T>> Search<T>(IQueryable<T> query, string text, int take, SearchTypos? typos, CancellationToken ct)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(take);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(take, Searches.TakeLimit);
        // Postgres's text can't hold one, so its refusal would otherwise come from binding the parameter, as a stored value's would.
        if (text.Contains('\0', StringComparison.Ordinal))
        {
            throw new OperationRefusedException(Error.Validation(LeveeErrors.InvalidInput, "A search's text can't hold a NUL character."));
        }
        var root = Feeds.RootOf(query, method => new InvalidOperationException(SearchChecks.SearchQueryShape.Format(typeof(T).Name, method)), Searches.Kept);
        if (root.EntityType.FindAnnotation(Searches.Annotation) is null)
        {
            throw new InvalidOperationException(SearchChecks.NotSearched.Format(typeof(T).Name));
        }
        var key = root.EntityType.FindPrimaryKey()!.Properties[0];
        var stored = Searches.Stored(key);
        var function = root.EntityType.Model.FindDbFunction(Searches.Functions[stored])
            ?? throw new InvalidOperationException(SearchChecks.NotSearched.Format(typeof(T).Name));
        var schema = root.EntityType.Model.FindEntityType(typeof(LeveeAuditRecord))?.GetSchema() ?? "public";
        if (function.Schema != schema)
        {
            throw new InvalidOperationException(SearchChecks.SearchBeforeAudit.Format(typeof(T).Name, schema));
        }
        var relation = AuditedAggregate.RelationOf(root.EntityType);
        var asked = typos?.ToString().ToLowerInvariant();
        Func<int, IQueryable> found = cap => query.Provider.CreateQuery(Expression.Call(Searches.Functions[stored],
            Expression.Constant(relation), Expression.Constant(text), Expression.Constant(cap), Expression.Constant(asked, typeof(string))));
        return (Task<SearchPage<T>>)Searches.PageMethod.MakeGenericMethod(typeof(T), key.ClrType, stored)
            .Invoke(null, [query, found, key, take, ct])!;
    }
}

internal enum SearchKind
{
    Words,
    Email,
    Phone,
    Code,

    /// <summary>The words of an email field's name, the part before its <c>@</c>.</summary>
    EmailName,
}

internal sealed record SearchField(SearchKind Kind, string Path);

/// <summary>
/// An entity's search as its mapping declared it, kept as the entity's annotation so a migration's own target model, replayed
/// later, installs what was declared when it was written. Fields are named by their property paths, resolved to columns there.
/// </summary>
internal sealed record SearchDefinition(SearchTypos Typos, IReadOnlyList<SearchField> Fields)
{
    private const string Version = "1";

    public override string ToString() =>
        string.Join(";", new[] { Version, Typos.ToString().ToLowerInvariant() }.Concat(Fields.Select(f => $"{Letter(f.Kind)}:{f.Path}")));

    public static SearchDefinition Parse(string text)
    {
        var parts = text.Split(';');
        if (parts.Length < 3 || parts[0] != Version || !Enum.TryParse<SearchTypos>(parts[1], ignoreCase: true, out var typos))
        {
            throw new InvalidOperationException($"A search declared as '{text}' isn't one this release of Levee reads.");
        }
        return new(typos, [.. parts.Skip(2).Select(p => new SearchField(p[0] switch
        {
            'w' => SearchKind.Words,
            'e' => SearchKind.Email,
            'p' => SearchKind.Phone,
            'c' => SearchKind.Code,
            'n' => SearchKind.EmailName,
            _ => throw new InvalidOperationException($"A search declared as '{text}' isn't one this release of Levee reads."),
        }, p[2..]))]);
    }

    public static char Letter(SearchKind kind) => kind switch
    {
        SearchKind.Words => 'w',
        SearchKind.Email => 'e',
        SearchKind.Phone => 'p',
        SearchKind.EmailName => 'n',
        _ => 'c',
    };
}

/// <summary>A declared search resolved against a model: its table, its key's column and each field's column, numbered.</summary>
internal sealed record ResolvedSearch(IReadOnlyEntityType Type, string Relation, string Key, SearchTypos Typos, IReadOnlyList<(SearchKind Kind, string Column, int Number)> Fields)
{
    /// <summary>What the installation records and the Host's start compares: everything that, changed, makes its stored terms another's.</summary>
    public string Definition =>
        $"levee-search/1;{Typos.ToString().ToLowerInvariant()};key={Key};" + string.Join(";", Fields.Select(f => $"{SearchDefinition.Letter(f.Kind)}{f.Number}={f.Column}"));
}

/// <summary>One candidate of a search, as <c>levee_search</c> answers it: never a table, never written.</summary>
internal sealed class SearchHit<TKey>
{
    public TKey Key { get; set; } = default!;

    public int Rank { get; set; }

    public bool Truncated { get; set; }
}

internal static class Searches
{
    public const string Annotation = "Levee:Search";

    /// <summary>The candidates a search ranks first before the app's filters keep a page of them.</summary>
    public const int Cap = 1000;

    /// <summary>The most candidates a search ranks, past the first thousand, while the app's filters haven't filled its page.</summary>
    public const int Ceiling = 100_000;

    /// <summary>
    /// How many of the best candidates each step ranks: every step works out every match again, so each reads ten times as far
    /// as the last, and a page the first thousand fills costs one.
    /// </summary>
    public static readonly int[] Steps = [Cap, 10 * Cap, Ceiling];

    public const int TakeLimit = 100;

    /// <summary>Whether a field is stored as words: a words field's, or an email's name.</summary>
    public static bool IsWords(SearchKind kind) => kind is SearchKind.Words or SearchKind.EmailName;

    public static readonly MethodInfo PageMethod = typeof(Searches).GetMethod(nameof(PageAsync), BindingFlags.Static | BindingFlags.NonPublic)!;

    /// <summary>A key's stored type, and its type in SQL.</summary>
    public static readonly IReadOnlyDictionary<Type, string> KeyTypes = new Dictionary<Type, string>
    {
        [typeof(Guid)] = "uuid",
        [typeof(string)] = "text",
        [typeof(short)] = "smallint",
        [typeof(int)] = "integer",
        [typeof(long)] = "bigint",
    };

    public static Type Stored(IReadOnlyProperty key) => key.GetValueConverter()?.ProviderClrType ?? key.GetProviderClrType() ?? key.ClrType;

    /// <summary>
    /// The candidates of a search of a table keyed by <paramref name="stored"/>, as <c>levee_search</c> answers them through its
    /// wrapper for that key type: a keyless shape mapped to no table, so no migration makes one, read by a function of the model.
    /// </summary>
    public static void MapHits(IMutableModel model, Type stored)
    {
        var hit = typeof(SearchHit<>).MakeGenericType(stored);
        if (model.FindEntityType(hit) is null)
        {
            var type = model.AddEntityType(hit);
            type.IsKeyless = true;
            type.SetTableName(null);
            // Named here, so a naming convention of the app's own can't rename what the function answers.
            type.FindProperty(nameof(SearchHit<int>.Key))!.SetColumnName("key");
            type.FindProperty(nameof(SearchHit<int>.Rank))!.SetColumnName("rank");
            type.FindProperty(nameof(SearchHit<int>.Truncated))!.SetColumnName("truncated");
        }
        if (model.FindDbFunction(Functions[stored]) is null)
        {
            var function = model.AddDbFunction(Functions[stored]);
            function.Name = $"levee_search_{KeyTypes[stored]}";
            function.Schema = model.FindEntityType(typeof(LeveeAuditRecord))?.GetSchema() ?? "public";
        }
    }

    /// <summary>Each key type's function: only ever translated into SQL, as <c>levee_search_&lt;type&gt;</c>.</summary>
    public static readonly IReadOnlyDictionary<Type, MethodInfo> Functions = new Dictionary<Type, MethodInfo>
    {
        [typeof(Guid)] = typeof(Searches).GetMethod(nameof(Uuid), BindingFlags.Static | BindingFlags.NonPublic)!,
        [typeof(string)] = typeof(Searches).GetMethod(nameof(Text), BindingFlags.Static | BindingFlags.NonPublic)!,
        [typeof(short)] = typeof(Searches).GetMethod(nameof(Smallint), BindingFlags.Static | BindingFlags.NonPublic)!,
        [typeof(int)] = typeof(Searches).GetMethod(nameof(Integer), BindingFlags.Static | BindingFlags.NonPublic)!,
        [typeof(long)] = typeof(Searches).GetMethod(nameof(Bigint), BindingFlags.Static | BindingFlags.NonPublic)!,
    };

    private static IQueryable<SearchHit<Guid>> Uuid(string relation, string text, int cap, string? typos) => throw new InvalidOperationException("Only translated into SQL.");

    private static IQueryable<SearchHit<string>> Text(string relation, string text, int cap, string? typos) => throw new InvalidOperationException("Only translated into SQL.");

    private static IQueryable<SearchHit<short>> Smallint(string relation, string text, int cap, string? typos) => throw new InvalidOperationException("Only translated into SQL.");

    private static IQueryable<SearchHit<int>> Integer(string relation, string text, int cap, string? typos) => throw new InvalidOperationException("Only translated into SQL.");

    private static IQueryable<SearchHit<long>> Bigint(string relation, string text, int cap, string? typos) => throw new InvalidOperationException("Only translated into SQL.");

    /// <summary>
    /// The property a field names (a scalar of the entity's own, or one of its complex value's), refused if secret or sealed, and
    /// unless stored as text or, as words, as a whole number that isn't an enum's.
    /// </summary>
    public static string PathOf<T>(EntityTypeBuilder<T> entity, Expression<Func<T, object?>> field, SearchKind kind)
        where T : class
    {
        var body = field.Body is UnaryExpression { NodeType: ExpressionType.Convert } convert ? convert.Operand : field.Body;
        var members = new List<MemberInfo>();
        while (body is MemberExpression { Member: var member } access)
        {
            members.Insert(0, member);
            body = access.Expression;
        }
        if (body is not ParameterExpression || members.Count is 0 or > 2)
        {
            throw new ArgumentException(SearchChecks.NotAField.Format(typeof(T).Name, field), nameof(field));
        }
        var path = string.Join(".", members.Select(m => m.Name));
        if (members.Any(m => m.GetCustomAttribute<SecretAttribute>() is not null))
        {
            throw new InvalidOperationException(SearchChecks.SecretSearched.Format(typeof(T).Name, path));
        }
        IReadOnlyProperty property;
        if (members.Count == 1)
        {
            property = entity.Property(members[0].Name).Metadata;
        }
        else
        {
            var complex = entity.Metadata.FindComplexProperty(members[0].Name)
                ?? throw new ArgumentException(SearchChecks.NotAField.Format(typeof(T).Name, field), nameof(field));
            property = complex.ComplexType.FindProperty(members[1].Name)
                ?? throw new ArgumentException(SearchChecks.NotAField.Format(typeof(T).Name, field), nameof(field));
        }
        var stored = Nullable.GetUnderlyingType(Stored(property)) ?? Stored(property);
        // An enum with no conversion of its own is stored as a number by the provider: Stored names the enum.
        if (stored != typeof(string) && (Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType).IsEnum)
        {
            throw new InvalidOperationException(SearchChecks.EnumSearched.Format(typeof(T).Name, path, members[^1].Name));
        }
        if (SealedColumns.IsSealed(property.ClrType) || (stored != typeof(string) && !WholeNumbers.Contains(stored)))
        {
            throw new InvalidOperationException(SearchChecks.FieldNotText.Format(typeof(T).Name, path, stored.Name));
        }
        if (stored != typeof(string) && kind != SearchKind.Words)
        {
            throw new InvalidOperationException(SearchChecks.NumberIdentified.Format(typeof(T).Name, path, stored.Name));
        }
        return path;
    }

    /// <summary>Each table <paramref name="model"/> declares searched, resolved against it.</summary>
    public static IEnumerable<ResolvedSearch> Of(IReadOnlyModel model) =>
        model.GetEntityTypes()
            .Where(e => e.FindAnnotation(Annotation)?.Value is string)
            .Select(e => Resolve(e, SearchDefinition.Parse((string)e.FindAnnotation(Annotation)!.Value!)))
            .OrderBy(s => s.Relation, StringComparer.Ordinal);

    /// <summary>
    /// Each table <paramref name="model"/> maps and declares no search on, quoted as SQL names it: the tables whose searches it
    /// may remove. One it doesn't map is another model's.
    /// </summary>
    public static IEnumerable<string> Unsearched(IReadOnlyModel model)
    {
        var searched = Of(model).Select(s => s.Relation).ToHashSet(StringComparer.Ordinal);
        return model.GetEntityTypes()
            .Where(e => e.GetTableName() is not null)
            .Select(e => (Bare: e.GetSchema() is { } schema ? $"{schema}.{e.GetTableName()}" : e.GetTableName()!,
                Quoted: e.GetSchema() is { } named ? $"{Quote(named)}.{Quote(e.GetTableName()!)}" : Quote(e.GetTableName()!)))
            .Where(t => !searched.Contains(t.Bare))
            .Select(t => t.Quoted).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);

        static string Quote(string name) => $"\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }

    private static ResolvedSearch Resolve(IReadOnlyEntityType type, SearchDefinition definition)
    {
        // Its own table, whole: an owned type, a hierarchy, a table shared with another entity or an entity split over tables each
        // hold rows or columns its key doesn't name alone.
        if (type.GetTableName() is not { } name || type.IsOwned() || type.BaseType is not null || type.GetDirectlyDerivedTypes().Any()
            || type.GetMappingFragments().Any()
            || type.Model.GetEntityTypes().Any(e => e != type && e.GetTableName() == name && e.GetSchema() == type.GetSchema()))
        {
            throw new InvalidOperationException(SearchChecks.SearchNotATable.Format(type.DisplayName()));
        }
        var table = StoreObjectIdentifier.Table(name, type.GetSchema());
        var relation = type.GetSchema() is { } schema ? $"{schema}.{name}" : name;
        var key = type.FindPrimaryKey()?.Properties is [var one] ? one.GetColumnName(table)! : throw new InvalidOperationException(SearchChecks.SearchUnkeyed.Format(type.DisplayName()));
        var number = 0;
        var fields = definition.Fields
            .OrderBy(f => f.Kind == SearchKind.Words ? 0 : 1)
            .Select(f => (f.Kind, Column(type, table, f), ++number))
            .ToList();
        return new(type, relation, key, definition.Typos, fields);
    }

    private static string Column(IReadOnlyEntityType type, StoreObjectIdentifier table, SearchField field)
    {
        var path = field.Path;
        var parts = path.Split('.');
        var property = parts.Length == 1 ? type.FindProperty(parts[0]) : type.FindComplexProperty(parts[0])?.ComplexType.FindProperty(parts[1]);
        var column = property?.GetColumnName(table) ?? throw new InvalidOperationException($"{type.DisplayName()} searches {path}, which it doesn't map.");
        // A string stored as text, or a words field's whole number as one; one stored as JSON, XML or another type reads as
        // more than its words.
        if (property.GetColumnType(table) is { } stored && !TextStoreTypes.Any(t => stored.StartsWith(t, StringComparison.OrdinalIgnoreCase))
            && !(field.Kind == SearchKind.Words && WholeNumberStoreTypes.Contains(stored, StringComparer.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(SearchChecks.FieldNotText.Format(type.DisplayName(), path, stored));
        }
        return column;
    }

    private static readonly string[] TextStoreTypes = ["text", "character varying", "varchar", "character", "char", "citext"];

    private static readonly string[] WholeNumberStoreTypes = ["smallint", "integer", "bigint", "int2", "int4", "int8", "int"];

    public static bool IsWholeNumber(string storeType) => WholeNumberStoreTypes.Contains(storeType, StringComparer.OrdinalIgnoreCase);

    /// <summary>What a words field may be stored as besides text: read as its digits, cast to text by its generation's code.</summary>
    private static readonly Type[] WholeNumbers = [typeof(short), typeof(int), typeof(long)];

    /// <summary>What a search's query may carry beyond a feed's: its rows are read by the query itself, so whether they load what they auto-include is the app's.</summary>
    public static readonly IReadOnlySet<MethodInfo> Kept = new HashSet<MethodInfo>
    {
        typeof(EntityFrameworkQueryableExtensions).GetMethod(nameof(EntityFrameworkQueryableExtensions.IgnoreAutoIncludes))!,
    };

    private static async Task<SearchPage<T>> PageAsync<T, TKey, TStored>(IQueryable<T> query, Func<int, IQueryable> found, IProperty key, int take, CancellationToken ct)
        where T : class
        where TKey : notnull
    {
        var name = key.Name;
        var loadable = Loadable(query, key.DeclaringType.ContainingEntityType, Ignores(query));
        List<TKey> keys = [];
        var truncated = false;
        // Each step ranks the best candidates afresh, further than the last, and takes the page from them in one statement: a
        // page is never pieced together from two snapshots.
        foreach (var cap in Steps)
        {
            ct.ThrowIfCancellationRequested();
            // Every candidate left joined to the rows the filters keep, matched rows first in the search's order: a row the filters
            // drop leaves its candidate unmatched, so the page still says whether the candidates were capped when no row is kept.
            // Only keys: a row's collections can't be read through a join to the candidates, which have no key of their own.
            var hits = await (
                from h in (IQueryable<SearchHit<TStored>>)found(cap)
                join e in loadable on h.Key equals (TStored)(object)EF.Property<TKey>(e, name)! into kept
                from e in kept.DefaultIfEmpty()
                // The key's own column, so ties fall in the order of its collation, as the candidates were capped in.
                orderby e == null, h.Rank, EF.Property<TKey>(e!, name) descending
                select new Hit<TKey>(e == null ? null : new Match<TKey>(EF.Property<TKey>(e, name)), h.Truncated))
                .Take(take)
                .ToListAsync(ct);
            keys = [.. hits.Where(h => h.Row is not null).Select(h => h.Row!.Key)];
            // A full page is the first rows the filters keep, however many candidates are left past the cap.
            truncated = keys.Count < take && hits.Any(h => h.Truncated);
            if (!truncated)
            {
                break;
            }
        }
        if (keys.Count == 0)
        {
            return new SearchPage<T>([], truncated);
        }
        // Read again by key through the query itself, so what it includes, tracks and tags, and its filters, hold on the rows.
        var rows = (await query
            .Where(e => keys.Contains(EF.Property<TKey>(e, name)))
            .Select(e => new Loaded<T, TKey>(e, EF.Property<TKey>(e, name)))
            .ToListAsync(ct))
            // EF's own equality for the key, which a key of a class of the app's may be given in place of its Equals.
            .ToDictionary(r => r.Key, r => r.Value, (IEqualityComparer<TKey>)key.GetKeyValueComparer());
        return new SearchPage<T>([.. keys.Where(rows.ContainsKey).Select(k => rows[k])], truncated);
    }

    /// <summary>
    /// The rows of <paramref name="query"/> a read of its entities returns: EF reads a required principal it auto-includes by an
    /// inner join, so a row whose principal the filters or the policy hide is never returned, and gives way to the next before the
    /// page is taken.
    /// </summary>
    private static IQueryable<T> Loadable<T>(IQueryable<T> query, IReadOnlyEntityType type, bool ignored)
    {
        if (ignored)
        {
            return query;
        }
        var row = Expression.Parameter(typeof(T), "e");
        var loaded = Required(row, type, new HashSet<IReadOnlyEntityType> { type }).Aggregate((Expression?)null, (all, one) => all is null ? one : Expression.AndAlso(all, one));
        return loaded is null ? query : query.Where(Expression.Lambda<Func<T, bool>>(loaded, row));
    }

    /// <summary>Each required principal EF inner joins in reading <paramref name="type"/>'s auto-includes, through <paramref name="owner"/>, not null.</summary>
    private static IEnumerable<Expression> Required(Expression owner, IReadOnlyEntityType type, HashSet<IReadOnlyEntityType> path)
    {
        foreach (var navigation in type.GetNavigations())
        {
            // Only from the dependent of a required key: a dependent, required or not, is left joined.
            if (!navigation.IsEagerLoaded || navigation.IsCollection || !navigation.IsOnDependent || !navigation.ForeignKey.IsRequired
                || navigation.TargetEntityType.IsOwned() || path.Contains(navigation.TargetEntityType))
            {
                continue;
            }
            var target = Expression.Call(typeof(EF), nameof(EF.Property), [navigation.ClrType], owner, Expression.Constant(navigation.Name));
            yield return Expression.NotEqual(target, Expression.Constant(null, navigation.ClrType));
            foreach (var further in Required(target, navigation.TargetEntityType, new HashSet<IReadOnlyEntityType>(path) { navigation.TargetEntityType }))
            {
                yield return further;
            }
        }
    }

    private static bool Ignores(IQueryable query)
    {
        var expression = query.Expression;
        while (expression is MethodCallExpression call)
        {
            if (call.Method.IsGenericMethod && Kept.Contains(call.Method.GetGenericMethodDefinition()))
            {
                return true;
            }
            expression = call.Arguments[0];
        }
        return false;
    }

    private sealed record Hit<TKey>(Match<TKey>? Row, bool Truncated);

    private sealed record Match<TKey>(TKey Key);

    private sealed record Loaded<T, TKey>(T Value, TKey Key);
}

/// <summary>What a search refuses as it's declared, read and started.</summary>
internal static class SearchChecks
{
    private const string Area = "Search";

    public static readonly RunTimeCheck SearchUnkeyed = new(Area,
        "{0} is searched, but isn't keyed by one column of a uuid, an integer or text, so a search can't name the row it found. "
        + "Fix: declare its key first, one column (e.HasKey(x => x.Id)), its conversion with it, then e.HasSearch(...).");

    public static readonly RunTimeCheck NothingSearched = new(Area,
        "{0} declares a search of no field. Fix: e.HasSearch(s => s.Words(x => x.<YourName>)), and an identifier with .Email, .Phone or .Code.");

    public static readonly RunTimeCheck NotAField = new(Area,
        "{0}'s search names {1}, which isn't a property of it or of its complex value. Fix: s.Words(x => x.<YourProperty>), or x => x.<YourValue>.<YourProperty>.");

    public static readonly RunTimeCheck FieldTwice = new(Area,
        "{0}'s search names {1} twice as words, or as two identifiers (an email's name made words is its words). Fix: name a field at most once as words and once as one identifier: "
        + "s.Words(x => x.{1}) and one of .Email(x => x.{1}), .Phone(x => x.{1}) or .Code(x => x.{1}); or .Email(x => x.{1}, nameAsWords: true) alone, the part before its @ its words.");

    public static readonly RunTimeCheck SecretSearched = new(Area,
        "{0}'s search names {1}, which is [Secret]: its words would be kept in Levee's search tables, readable by its search. "
        + "Fix: search the fields a person may be found by, never a secret one; a [Personal] field may be searched.");

    public static readonly RunTimeCheck FieldNotText = new(Area,
        "{0}'s search names {1}, stored as {2}, neither text nor a whole number: it has no words a person types, and a sealed value is never read. "
        + "Fix: search a property stored as text or a whole number (a value object converted to either is), or leave it out.");

    public static readonly RunTimeCheck NumberIdentified = new(Area,
        "{0}'s search names {1}, stored as {2}, as an identifier, which is matched as text. "
        + "Fix: search the number by its words, s.Words(x => x.{1}), or name a property stored as text as the identifier.");

    public static readonly RunTimeCheck EnumSearched = new(Area,
        "{0}'s search names {1}, an enum stored as a number: its words would be digits no one types. "
        + "Fix: store it by its name, e.Property(x => x.{2}).HasConversion<string>(), to search it as words, or leave it out.");

    public static readonly RunTimeCheck SearchNotATable = new(Area,
        "{0} is searched, but isn't mapped to a table of its own, whole (a view, an owned type, a hierarchy, a table shared with another entity, an entity split over tables, no table). "
        + "Fix: search an entity mapped alone to its own table with e.ToTable(\"<your_table>\").");

    public static readonly RunTimeCheck SearchBeforeAudit = new(Area,
        "{0} is searched, but its search was declared before Levee's audit was mapped in {1}, so it would read Levee's search from another schema. "
        + "Fix: call modelBuilder.AddLeveeAudit() first in OnModelCreating, then the entity's e.HasSearch(...).");

    public static readonly RunTimeCheck NotSearched = new(Area,
        "{0} isn't searched, so there are no words of it to find. Fix: e.HasSearch(s => s.Words(x => x.<YourName>)) in the context's model for {0}, "
        + "then dotnet ef migrations add, which writes migrationBuilder.EnableDeclaredSearch(TargetModel) into the migration's Up.");

    public static readonly RunTimeCheck SearchQueryShape = new(Area,
        "A search of {0} was asked of a query with {1} on it: only the set's own rows, filtered, are found and ranked (a join can repeat a row, "
        + "a projection loses its key, an order or a Take is the search's). "
        + "Fix: <yourContext>.Set<{0}>().Where(x => <yourCondition>).SearchAsync(<yourText>, <yourTake>, ct), and map what it answers after.");

    public static readonly RunTimeCheck SearchUntargeted = new(Area,
        "EnableDeclaredSearch was called in a migration with no Designer, so it has no target model to read the declared searches from. "
        + "Fix: add the migration with dotnet ef migrations add, which writes its Designer, and call migrationBuilder.EnableDeclaredSearch(TargetModel, schema: \"{0}\") in its Up.");

    public static readonly StartupCheck SearchUnheld = new(Area,
        "A searched table isn't held as Levee holds it, so a search could miss a row or answer an old one: {0}. "
        + "Fix: migrationBuilder.EnableDeclaredSearch(TargetModel) in a migration after the change: dotnet ef migrations add writes it where the "
        + "mapping changed, and it's written by hand into a new migration's Up for anything else (an isolation or a column changed by hand, a Down run); a table still filling is filled by "
        + "LeveeSchema.FillSearch() run as the owner after the migrations, as the Tool runs it.");

    public static readonly StartupCheck SearchUngranted = new(Area,
        "The app's role can't run Levee's search ({0}), so every search would fail. Fix: run Levee's grants again as the owner, "
        + "after the migration that installed it (LeveeSchema.Grants(\"<your_app_role>\")).");
}
