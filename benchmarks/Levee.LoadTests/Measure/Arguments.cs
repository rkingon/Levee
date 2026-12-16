using System.Globalization;

namespace Levee.LoadTests;

internal enum Route
{
    Direct,
    PgBouncer,
    Both,
}

internal sealed record Endpoint(string Host, int Port)
{
    public static Endpoint? Parse(string text)
    {
        var colon = text.LastIndexOf(':');
        return colon > 0 && int.TryParse(text[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is > 0 and < 65536
            ? new(text[..colon], port)
            : null;
    }

    public override string ToString() => $"{Host}:{Port}";
}

/// <summary>What a run was asked for. A setting left out is the scenario's own default, so each reads it with its own.</summary>
internal sealed record Arguments
{
    public static readonly IReadOnlyList<string> Scenarios = ["pool", "isolation", "rls", "sustained", "hot", "signin", "all"];

    public const string Usage = """
        dotnet run -c Release --project benchmarks/Levee.LoadTests -- <scenario> [options]

        Scenarios: pool, isolation, rls, sustained, hot, signin, all

          --duration <30s|10m>      each measured cell (sustained: the whole run)
          --warmup <10s>            before each cell, not measured
          --tenants <10,100,1k,10k> tenant counts (rls: each a cell; others: the first)
          --rows <10k,1m>           rls: rows in the table, each a cell
          --pools <4,8,16,32,64>    pool: pool sizes (through PgBouncer, its server pool)
          --concurrency <64>        closed-loop workers
          --bursts <50,200,1000>    signin: concurrent sign-ins per burst
          --hot-share <0.9>         hot: the share of the workers on the hot tenant
          --lock-timeout <2s>       hot: the app role's lock_timeout
          --route <direct|pgbouncer|both>
          --postgres <localhost:55432>   compose's Postgres, as its superuser
          --pgbouncer <localhost:56432>  compose's PgBouncer
          --out <dir>               where the markdown goes (benchmarks/Levee.LoadTests/results)
        """;

    public required string Scenario { get; init; }

    public TimeSpan? Duration { get; init; }

    public TimeSpan? Warmup { get; init; }

    public IReadOnlyList<long>? Tenants { get; init; }

    public IReadOnlyList<long>? Rows { get; init; }

    public IReadOnlyList<long>? Pools { get; init; }

    public int? Concurrency { get; init; }

    public IReadOnlyList<long>? Bursts { get; init; }

    public double HotShare { get; init; } = 0.9;

    public TimeSpan LockTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The workers the hot tenant keeps of <paramref name="concurrency"/> at <paramref name="share"/>, the rest on the cold
    /// tenants: refused where either group would be empty, as there'd be nothing to read the other against.
    /// </summary>
    public static int HotWorkers(int concurrency, double share)
    {
        var hot = (int)Math.Round(concurrency * share);
        if (hot < 1 || hot >= concurrency)
        {
            throw new ArgumentException($"--hot-share {share} of {concurrency} workers puts {hot} on the hot tenant and {concurrency - hot} on the others, "
                + "and each needs one at least. Fix: --concurrency 2 or more, and a --hot-share that leaves a worker on each side (0.9 of 64 puts 58 and 6).");
        }
        return hot;
    }

    public Route Route { get; init; } = Route.Both;

    public Endpoint Postgres { get; init; } = new("localhost", 55432);

    public Endpoint PgBouncer { get; init; } = new("localhost", 56432);

    public string? Out { get; init; }

    /// <summary>The arguments as given, for a report's header: a result is read with what produced it.</summary>
    public string Line { get; init; } = "";

    public static (Arguments? Value, string? Error) Parse(IReadOnlyList<string> args)
    {
        if (args.Count == 0 || !Scenarios.Contains(args[0]))
        {
            return (null, args.Count == 0 ? "No scenario." : $"'{args[0]}' isn't a scenario.");
        }
        var parsed = new Arguments { Scenario = args[0], Line = string.Join(' ', args) };
        for (var i = 1; i < args.Count; i++)
        {
            var name = args[i];
            if (i + 1 >= args.Count)
            {
                return (null, $"{name} needs a value.");
            }
            var value = args[++i];
            (Arguments? Next, string? Why) result = name switch
            {
                "--duration" => Span(value) is { } d ? (parsed with { Duration = d }, null) : (null, Not(name, value, "a duration (30s, 10m, 500ms)")),
                "--warmup" => Span(value) is { } w ? (parsed with { Warmup = w }, null) : (null, Not(name, value, "a duration (10s)")),
                "--tenants" => Counts(value) is { } t ? (parsed with { Tenants = t }, null) : (null, Not(name, value, "a list of counts (10,100,1k)")),
                "--rows" => Counts(value) is { } r ? (parsed with { Rows = r }, null) : (null, Not(name, value, "a list of counts (10k,1m)")),
                "--pools" => Counts(value) is { } p ? (parsed with { Pools = p }, null) : (null, Not(name, value, "a list of pool sizes (4,8,16)")),
                "--bursts" => Counts(value) is { } b ? (parsed with { Bursts = b }, null) : (null, Not(name, value, "a list of counts (50,200)")),
                "--concurrency" => Counts(value) is [var c] && c <= 10_000 ? (parsed with { Concurrency = (int)c }, null) : (null, Not(name, value, "a worker count")),
                "--hot-share" => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s is > 0 and < 1
                    ? (parsed with { HotShare = s }, null) : (null, Not(name, value, "a share between 0 and 1")),
                "--lock-timeout" => Span(value) is { } l && l > TimeSpan.Zero ? (parsed with { LockTimeout = l }, null) : (null, Not(name, value, "a duration (2s)")),
                "--route" => Enum.TryParse<Route>(value, ignoreCase: true, out var route) && Enum.IsDefined(route)
                    ? (parsed with { Route = route }, null) : (null, Not(name, value, "direct, pgbouncer or both")),
                "--postgres" => Endpoint.Parse(value) is { } pg ? (parsed with { Postgres = pg }, null) : (null, Not(name, value, "host:port")),
                "--pgbouncer" => Endpoint.Parse(value) is { } pb ? (parsed with { PgBouncer = pb }, null) : (null, Not(name, value, "host:port")),
                "--out" => (parsed with { Out = value }, null),
                _ => (null, $"{name} isn't an option."),
            };
            if (result.Next is null)
            {
                return (null, result.Why);
            }
            parsed = result.Next;
        }
        return (parsed, null);
    }

    private static string Not(string name, string value, string what) => $"{name} '{value}' isn't {what}.";

    /// <summary>A duration as a person writes one: a whole number and its unit.</summary>
    public static TimeSpan? Span(string text)
    {
        var unit = text.TrimStart("0123456789".ToCharArray());
        var digits = text[..^unit.Length];
        if (digits.Length == 0 || !long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
        {
            return null;
        }
        return unit switch
        {
            "ms" => TimeSpan.FromMilliseconds(n),
            "s" => TimeSpan.FromSeconds(n),
            "m" => TimeSpan.FromMinutes(n),
            "h" => TimeSpan.FromHours(n),
            _ => null,
        };
    }

    /// <summary>Counts, comma-separated, each a whole number above zero, <c>k</c> and <c>m</c> as thousands and millions.</summary>
    public static IReadOnlyList<long>? Counts(string text)
    {
        var counts = new List<long>();
        foreach (var part in text.Split(','))
        {
            var (digits, scale) = part.EndsWith('k') ? (part[..^1], 1_000L) : part.EndsWith('m') ? (part[..^1], 1_000_000L) : (part, 1L);
            if (!long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n == 0 || n > long.MaxValue / scale)
            {
                return null;
            }
            counts.Add(n * scale);
        }
        return counts;
    }
}
