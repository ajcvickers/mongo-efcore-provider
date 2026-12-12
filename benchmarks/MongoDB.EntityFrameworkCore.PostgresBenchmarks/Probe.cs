using System.Diagnostics;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace MongoDB.EntityFrameworkCore.Benchmarks;

// Everything that did not work, kept for the report: a failure is a result, not an interruption.
internal static class Failures
{
    // Provider could not be reached or its database could not be created.
    public static readonly Dictionary<string, string> Unavailable = new();

    // A seeding stage that threw after the database existed.
    public static readonly List<(string Provider, string Stage, string Detail)> SeedStages = [];

    public static string Describe(Exception ex)
    {
        // The innermost message is usually the provider's own ("... is not supported"): lead with the type that EF threw.
        // FileNotFoundException and friends often have no message: the file is the point.
        var message = (ex is FileNotFoundException { FileName: { } file } ? $"{ex.Message} {file}" : ex.Message).ReplaceLineEndings(" ");
        if (message.Length > 400)
            message = message[..400] + "...";
        var innerMessage = ex.InnerException?.Message.ReplaceLineEndings(" ");
        var inner = innerMessage is null ? "" : $" [inner {ex.InnerException!.GetType().Name}: {innerMessage[..Math.Min(200, innerMessage.Length)]}]";
        return $"{ex.GetType().Name}: {message}{inner}";
    }
}

// Status: ok | error | wrong-result | timeout | unavailable | not-applicable | fallback (Mongo only: not natively translated)
internal sealed record ProbeResult(string Provider, string Shape, string Tier, string Status, string Value, double Ms, string Detail);

// Runs every shape once on every provider, without timing it for the report, before anything is benchmarked. Anything that throws,
// disagrees with the other providers, or takes too long is recorded and left out of the timed run.
internal static class Probe
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    public static readonly List<ProbeResult> Results = [];

    // The same for the async operations (AsyncOperations): Shape is the operation's name.
    public static readonly List<ProbeResult> AsyncResults = [];

    // Queries still running after the limit. They keep running on the server, so the probe waits for them before anything is timed,
    // and records how long they really took.
    private static readonly List<(string Provider, string Shape, Task<int> Task, Stopwatch Watch)> Late = [];

    // (provider, shape) pairs that passed, in shape-major order so a shape's providers run next to each other.
    public static IEnumerable<(string Provider, Shape Shape)> Passed(Func<Shape, bool>? where = null)
        => ShapeCatalogue.All.Where(s => where?.Invoke(s) ?? true).SelectMany(s => Results
            .Where(r => r.Shape == s.Name && r.Status == "ok").Select(r => (r.Provider, s)));

    public static void Run()
    {
        Results.Clear();
        var providers = Providers.Selected();

        foreach (var shape in ShapeCatalogue.All)
        {
            var outcomes = new List<ProbeResult>();
            foreach (var provider in providers)
                outcomes.Add(RunOne(provider, shape));

            // The reference is what most providers returned. A provider that disagrees is wrong, or is answering a different question
            // (the detail says what it returned): either way its time would not compare.
            var counts = outcomes.Where(o => o.Status == "ok").GroupBy(o => o.Value).OrderByDescending(g => g.Count()).ToList();
            if (counts.Count > 0)
            {
                var reference = counts[0].Key;
                var agreeing = counts[0].Count();
                for (var i = 0; i < outcomes.Count; i++)
                {
                    var o = outcomes[i];
                    if (o.Status == "ok" && o.Value != reference)
                        outcomes[i] = o with
                        {
                            Status = "wrong-result",
                            Detail = $"returned {o.Value}; {agreeing} of {outcomes.Count(x => x.Status is "ok" or "wrong-result")} providers returned {reference}"
                        };
                }
            }

            Results.AddRange(outcomes);
            Console.WriteLine($"[probe] {shape.Name,-34} " + string.Join(" ", outcomes.Select(o => $"{o.Provider}={Short(o.Status)}")));
        }

        SettleLate();
        RunAsync();
        Save();
        Summarise();
    }

    private static string Short(string status) => status switch
    {
        "ok" => "ok", "error" => "ERR", "wrong-result" => "WRONG", "timeout" => "TIMEOUT", "unavailable" => "n/a",
        "not-applicable" => "-", _ => status
    };

    private static ProbeResult RunOne(DbProvider provider, Shape shape)
    {
        if (provider.OrdersOnly && !shape.UsesOrders)
            return new(provider.Name, shape.Name, shape.Tier, "not-applicable", "", 0, "holds only the Order data");

        if (Failures.Unavailable.TryGetValue(provider.Name, out var why))
            return new(provider.Name, shape.Name, shape.Tier, "unavailable", "", 0, why);

        var watch = Stopwatch.StartNew();
        var task = Task.Run(() =>
        {
            using var ctx = Databases.Create(provider.Name);
            return shape.Query(ctx);
        });

        try
        {
            if (!task.Wait(Limit))
            {
                Late.Add((provider.Name, shape.Name, task, watch));
                return new(provider.Name, shape.Name, shape.Tier, "timeout", "", Limit.TotalMilliseconds,
                    $"no result after {Limit.TotalSeconds:F0}s; not benchmarked");
            }

            return new(provider.Name, shape.Name, shape.Tier, "ok", task.Result.ToString(), watch.Elapsed.TotalMilliseconds, "");
        }
        catch (AggregateException ex)
        {
            var inner = ex.GetBaseException();
            return new(provider.Name, shape.Name, shape.Tier, "error", "", watch.Elapsed.TotalMilliseconds, Failures.Describe(inner));
        }
    }

    private static void RunAsync()
    {
        AsyncResults.Clear();
        foreach (var (operation, query) in AsyncOperations.All)
        {
            var outcomes = new List<ProbeResult>();
            foreach (var provider in Providers.Selected())
            {
                if (provider.OrdersOnly)
                    continue;

                if (Failures.Unavailable.TryGetValue(provider.Name, out var why))
                {
                    outcomes.Add(new(provider.Name, operation, "async", "unavailable", "", 0, why));
                    continue;
                }

                var watch = Stopwatch.StartNew();
                try
                {
                    var task = Task.Run(async () =>
                    {
                        await using var ctx = Databases.Create(provider.Name);
                        return await query(ctx);
                    });
                    outcomes.Add(task.Wait(Limit)
                        ? new(provider.Name, operation, "async", "ok", task.Result.ToString(), watch.Elapsed.TotalMilliseconds, "")
                        : new(provider.Name, operation, "async", "timeout", "", Limit.TotalMilliseconds, $"no result after {Limit.TotalSeconds:F0}s"));
                }
                catch (AggregateException ex)
                {
                    outcomes.Add(new(provider.Name, operation, "async", "error", "", watch.Elapsed.TotalMilliseconds, Failures.Describe(ex.GetBaseException())));
                }
            }

            var reference = outcomes.Where(o => o.Status == "ok").GroupBy(o => o.Value).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
            for (var i = 0; i < outcomes.Count; i++)
                if (outcomes[i].Status == "ok" && outcomes[i].Value != reference)
                    outcomes[i] = outcomes[i] with { Status = "wrong-result", Detail = $"returned {outcomes[i].Value}; most providers returned {reference}" };

            AsyncResults.AddRange(outcomes);
            Console.WriteLine($"[probe] async {operation,-20} " + string.Join(" ", outcomes.Select(o => $"{o.Provider}={Short(o.Status)}")));
        }
    }

    private static void SettleLate()
    {
        foreach (var (provider, shape, task, watch) in Late)
        {
            // Up to ten more minutes each: the point is to have the server idle, not to wait for ever.
            var finished = SpinWait.SpinUntil(() => task.IsCompleted, TimeSpan.FromMinutes(10));
            var index = Results.FindIndex(r => r.Provider == provider && r.Shape == shape);
            var how = !finished ? "still running after 10 more minutes (abandoned)"
                : task.IsFaulted ? $"then failed after {watch.Elapsed.TotalSeconds:F0}s: {Failures.Describe(task.Exception!.GetBaseException())}"
                : $"finished after {watch.Elapsed.TotalSeconds:F0}s (a single execution, over the {Limit.TotalSeconds:F0}s limit)";
            Results[index] = Results[index] with { Detail = $"no result after {Limit.TotalSeconds:F0}s; {how}; not benchmarked" };
            Console.WriteLine($"[probe] late: {provider} {shape}: {how}");
        }

        Late.Clear();
    }

    private static void Summarise()
    {
        Console.WriteLine();
        foreach (var group in Results.GroupBy(r => r.Provider))
        {
            var counts = group.GroupBy(r => r.Status).OrderBy(g => g.Key).Select(g => $"{g.Key}={g.Count()}");
            Console.WriteLine($"[probe] {group.Key,-13} {string.Join(" ", counts)}");
        }
    }

    private static string Csv(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";

    // probe.csv: every (provider, shape) with its status. failures.csv: only the ones that are not ok, for the report.
    private static void Save()
    {
        var dir = Path.Combine(Directory.GetCurrentDirectory(), "BenchmarkDotNet.Artifacts");
        Directory.CreateDirectory(dir);

        static string Line(ProbeResult r) =>
            string.Join(",", Csv(r.Provider), Csv(r.Shape), Csv(r.Tier), Csv(r.Status), Csv(r.Value), r.Ms.ToString("F1"), Csv(r.Detail));

        const string header = "Provider,Shape,Tier,Status,Value,Ms,Detail";
        File.WriteAllLines(Path.Combine(dir, "probe.csv"), [header, .. Results.Select(Line)], new UTF8Encoding(false));
        File.WriteAllLines(Path.Combine(dir, "failures.csv"),
            [header, .. Results.Where(r => r.Status is not ("ok" or "not-applicable")).Select(Line)], new UTF8Encoding(false));

        File.WriteAllLines(Path.Combine(dir, "probe-async.csv"), [header, .. AsyncResults.Select(Line)], new UTF8Encoding(false));

        var stages = Failures.SeedStages.Select(s => $"{Csv(s.Provider)},{Csv(s.Stage)},{Csv(s.Detail)}");
        File.WriteAllLines(Path.Combine(dir, "seed-failures.csv"), ["Provider,Stage,Detail", .. stages], new UTF8Encoding(false));
    }
}
