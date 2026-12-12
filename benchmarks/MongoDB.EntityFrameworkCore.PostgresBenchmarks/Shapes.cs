using Microsoft.EntityFrameworkCore;

namespace MongoDB.EntityFrameworkCore.Benchmarks;

// One LINQ query, run unchanged against every database. It returns a checksum that must agree across them.
public sealed record Shape(string Tier, string Name, Func<BenchmarkDbContext, int> Query)
{
    // Order has the owned graph, so these also run against the jsonb mapping.
    public bool UsesOrders { get; init; }

    public override string ToString() => Name;
}

// The queries of the MongoDB benchmarks: HeadlineBenchmarks, SingleResultBenchmarks and ExtendedBenchmarks first, then the
// QueryShapeBenchmarks catalogue (its EF queries, verbatim).
public static class ShapeCatalogue
{
    private const int TargetIdValue = Databases.N / 2;
    private static int TargetId => TargetIdValue;

    private static readonly int[] InList = Enumerable.Range(0, 200).Select(i => i * 50).ToArray();

    private sealed class FlatDto
    {
        public BenchmarkKey Id { get; set; }
        public string Name { get; set; } = "";
        public double Rate { get; set; }
    }

    private sealed class FlatWrap(FlatItem item)
    {
        public FlatItem Item { get; } = item;
    }

    private static IQueryable<FlatItem> Flat(BenchmarkDbContext c) => c.FlatItems.AsNoTracking();
    private static IQueryable<Order> Orders(BenchmarkDbContext c) => c.Orders.AsNoTracking();

    public static readonly Shape[] All =
    [
        new("headline", "WhereToList",
            c => Flat(c).Where(f => f.Active).ToList().Count),
        new("headline", "WholeEntityToList",
            c => Flat(c).ToList().Count),
        new("headline", "WholeEntityToListTracked",
            c => c.FlatItems.ToList().Count),
        new("headline", "OrderByTake",
            c => Flat(c).OrderBy(f => f.Count).Take(100).ToList().Count),
        new("headline", "ReferenceInclude",
            c => c.Reviews.AsNoTracking().Include(r => r.Product).ToList().Count(r => r.Product != null)),
        new("single", "FirstById",
            c => { var id = TargetId; return Flat(c).First(f => f.Id == id).Count + 1; }),
        new("single", "FirstByIdTracked",
            c => { var id = TargetId; return c.FlatItems.First(f => f.Id == id).Count + 1; }),
        new("single", "SingleById",
            c => { var id = TargetId; return Flat(c).Single(f => f.Id == id).Count + 1; }),
        new("single", "FirstOrDefaultWhere",
            c => Flat(c).Where(f => f.Active).FirstOrDefault() is null ? 0 : 1),
        new("single", "Take1ToList",
            c => Flat(c).Where(f => f.Active).Take(1).ToList().Count),
        new("extended", "ComplexQuery",
            c => Orders(c).Where(o => o.Shipping.Address.Zip > 10_500 && o.Code != null).Include(o => o.Account)
                .OrderByDescending(o => o.Shipping.Address.City).ThenBy(o => o.Id).Skip(50).Take(1500).ToList().Count) { UsesOrders = true },
        new("extended", "WideWholeEntity",
            c => c.Wides.AsNoTracking().ToList().Count),
        new("extended", "NestedWholeEntity",
            c => Orders(c).ToList().Sum(o => o.Lines.Sum(l => l.Discounts.Count))) { UsesOrders = true },
        new("extended", "MediumWholeEntity",
            c => c.Mediums.AsNoTracking().ToList().Count),
        new("scalar", "CountAll",
            c => Flat(c).Count()),
        new("scalar", "CountWhere",
            c => Flat(c).Count(f => f.Active && f.Count > 2500)),
        new("scalar", "AnyMatch",
            c => Flat(c).Any(f => f.Count == 9999) ? 1 : 0),
        new("scalar", "SumRate",
            c => (int)Flat(c).Sum(f => f.Rate)),
        new("scalar", "MaxCount",
            c => Flat(c).Max(f => f.Count)),
        new("scalar", "AverageWhere",
            c => (int)Flat(c).Where(f => f.Active).Average(f => f.Rate)),
        new("filter", "FilterEquals",
            c => Flat(c).Where(f => f.Count == 4242).ToList().Count),
        new("filter", "FilterRange",
            c => Flat(c).Where(f => f.Count >= 2000 && f.Count < 3000 && f.Active).ToList().Count),
        new("filter", "FilterPrefix",
            c => Flat(c).Where(f => f.Name.StartsWith("flat-12")).ToList().Count),
        new("filter", "FilterContains",
            c => Flat(c).Where(f => f.Name.Contains("99")).ToList().Count),
        new("filter", "FilterInList",
            c => Flat(c).Where(f => InList.Contains(f.Count)).ToList().Count),
        new("projection", "ProjectScalar",
            c => Flat(c).Select(f => f.Count).ToList().Count),
        new("projection", "ProjectPair",
            c => Flat(c).Select(f => new { f.Id, f.Name }).ToList().Count),
        new("projection", "ProjectComputed",
            c => Flat(c).Select(f => new { f.Id, Score = f.Count * 2L + f.Big, f.Name.Length }).ToList().Count),
        new("projection", "ProjectDto",
            c => Flat(c).Select(f => new FlatDto { Id = f.Id, Name = f.Name, Rate = f.Rate }).ToList().Count),
        new("projection", "MediumProjectFew",
            c => c.Mediums.AsNoTracking().Select(m => new { m.Id, m.Prop001, m.Prop005 }).ToList().Count),
        new("projection", "MediumFilterProject",
            c => c.Mediums.AsNoTracking().Where(m => m.Prop001 > 5000 && m.Prop004).Select(m => new { m.Id, m.Prop003, m.Prop010 }).ToList().Count),
        new("shaping", "TopTen",
            c => Flat(c).OrderByDescending(f => f.Rate).Take(10).ToList().Count),
        new("shaping", "DeepPage",
            c => Flat(c).Where(f => f.Active).OrderBy(f => f.Count).Skip(1000).Take(20).ToList().Count),
        new("shaping", "Distinct",
            c => Flat(c).Select(f => f.Count % 100).Distinct().ToList().Count),
        new("shaping", "ConcatFilters",
            c => Flat(c).Where(f => f.Count < 100).Select(f => f.Name).Concat(Flat(c).Where(f => f.Count > 9900).Select(f => f.Name)).ToList().Count),
        new("grouping", "GroupByCount",
            c => Flat(c).GroupBy(f => f.Count % 10).Select(g => new { g.Key, N = g.Count(), Avg = g.Average(x => x.Rate) }).ToList().Count),
        new("grouping", "GroupByOwned",
            c => Orders(c).GroupBy(o => o.Shipping.Address.City).Select(g => new { City = g.Key, N = g.Count(), MaxZip = g.Max(o => o.Shipping.Address.Zip) }).ToList().Count) { UsesOrders = true },
        new("grouping", "GroupByTopThree",
            c => Orders(c).GroupBy(o => o.Shipping.Address.City).Select(g => new { City = g.Key, N = g.Count() }).OrderByDescending(x => x.N).ThenBy(x => x.City).Take(3).ToList().Count) { UsesOrders = true },
        new("grouping", "GroupByThousandKeys",
            c => Flat(c).GroupBy(f => f.Count % 1000).Select(g => new { g.Key, N = g.Count() }).ToList().Sum(r => r.N)),
        new("grouping", "GroupByUniqueKey",
            c => Flat(c).GroupBy(f => f.Count).Select(g => new { g.Key, Total = g.Sum(x => x.Rate) }).ToList().Count),
        new("grouping", "GroupByCompositeKey",
            c => Flat(c).GroupBy(f => new { f.Active, B = f.Count % 100 })
                .Select(g => new { g.Key.Active, g.Key.B, N = g.Count(), Max = g.Max(x => x.Rate) }).ToList().Sum(r => r.N)),
        new("grouping", "GroupByManyAccumulators",
            c => Flat(c).GroupBy(f => f.Count % 10)
                .Select(g => new { g.Key, N = g.Count(), Sum = g.Sum(x => x.Big), Min = g.Min(x => x.Count), Max = g.Max(x => x.Count), Avg = g.Average(x => x.Rate) })
                .ToList().Sum(r => r.N)),
        new("grouping", "GroupByFiltered",
            c => Flat(c).Where(f => f.Active).GroupBy(f => f.Count % 100).Select(g => new { g.Key, N = g.Count() }).ToList().Sum(r => r.N)),
        new("grouping", "GroupByHaving",
            c => Flat(c).GroupBy(f => f.Count % 1000).Where(g => g.Sum(x => x.Rate) > 25_000).Select(g => new { g.Key, Total = g.Sum(x => x.Rate) })
                .ToList().Count),
        new("grouping", "GroupByOwnedHighCardinality",
            c => Orders(c).GroupBy(o => o.Shipping.Address.Zip).Select(g => new { g.Key, N = g.Count() }).ToList().Sum(r => r.N)) { UsesOrders = true },
        new("grouping", "GroupByJoinedKey",
            c => c.Articles.AsNoTracking().GroupBy(a => a.Category!.Name).Select(g => new { g.Key, N = g.Count(), Views = g.Sum(a => a.Views) })
                .ToList().Sum(r => r.N)),
        new("grouping", "GroupByThenOrderPage",
            c => Flat(c).GroupBy(f => f.Count % 1000).Select(g => new { g.Key, N = g.Count(), Total = g.Sum(x => x.Rate) })
                .OrderByDescending(r => r.Total).ThenBy(r => r.Key).Skip(100).Take(100).ToList().Count),
        new("grouping", "GroupByWithElementList",
            c => Flat(c).Where(f => f.Count < 2000).GroupBy(f => f.Count % 20).Select(g => new { g.Key, Names = g.Select(x => x.Name).ToList() })
                .ToList().Sum(r => r.Names.Count)),
        new("owned", "OwnedFilter",
            c => Orders(c).Where(o => o.Shipping.Carrier == "air" && o.Shipping.Address.Zip > 11000).ToList().Count) { UsesOrders = true },
        new("owned", "OwnedProject",
            c => Orders(c).Select(o => new { o.Code, o.Shipping.Address.City, o.Shipping.Address.Zip }).ToList().Count) { UsesOrders = true },
        new("owned", "CollectionAny",
            c => Orders(c).Where(o => o.Lines.Any(l => l.Qty >= 3) && o.Shipping.Address.Zip < 10200).ToList().Count) { UsesOrders = true },
        new("owned", "CollectionCount",
            c => Orders(c).Select(o => new { o.Code, N = o.Lines.Count }).ToList().Count) { UsesOrders = true },
        new("owned", "NestedCollectionAny",
            c => Orders(c).Where(o => o.Lines.Any(l => l.Discounts.Count > 1) && o.Shipping.Address.Zip < 10100).ToList().Count) { UsesOrders = true },
        new("owned", "FilterSortPageProject",
            c => Orders(c).Where(o => o.Shipping.Address.Zip > 10500 && o.Shipping.Carrier == "air" && o.Code.StartsWith("order-"))
                .OrderBy(o => o.Shipping.Address.Zip).ThenBy(o => o.Id).Skip(100).Take(100).Select(o => new { o.Code, o.Shipping.Address.City }).ToList().Count) { UsesOrders = true },
        new("nonscalar", "ProjectOwnedReference",
            c => Orders(c).Select(o => new { o.Code, o.Shipping }).ToList().Sum(r => r.Shipping.Address.Zip > 0 ? 1 : 0)) { UsesOrders = true },
        new("nonscalar", "ProjectOwnedCollection",
            c => Orders(c).Select(o => new { o.Code, o.Lines }).ToList().Sum(r => r.Lines.Count)) { UsesOrders = true },
        new("nonscalar", "ProjectOwnedCollectionSelect",
            c => Orders(c).Select(o => new { o.Code, Skus = o.Lines.Select(l => l.Sku).ToList() }).ToList().Sum(r => r.Skus.Count)) { UsesOrders = true },
        new("nonscalar", "ProjectNestedConstruction",
            c => Orders(c).Select(o => new { o.Code, Where = new { o.Shipping.Address.City, o.Shipping.Address.Zip } }).ToList().Sum(r => r.Where.Zip > 0 ? 1 : 0)) { UsesOrders = true },
        new("nonscalar", "ProjectWholeEntityAndScalar",
            c => Flat(c).Select(f => new { Item = f, f.Name.Length }).ToList().Sum(r => r.Length > 0 ? 1 : 0)),
        new("nonscalar", "ProjectWholeEntityAndScalarTracked",
            c => c.FlatItems.Select(f => new { Item = f, f.Name.Length }).ToList().Sum(r => r.Length > 0 ? 1 : 0)),
        new("nonscalar", "ProjectJoinedEntityTracked",
            c => c.Reviews.Select(r => new { r.Stars, r.Product }).ToList().Count(r => r.Product != null)),
        new("nonscalar", "ProjectCtorWrappedEntity",
            c => Flat(c).Select(f => new FlatWrap(f)).ToList().Count),
        new("nonscalar", "ProjectCtorWrappedEntityTracked",
            c => c.FlatItems.Select(f => new FlatWrap(f)).ToList().Count),
        new("nonscalar", "ProjectJoinedEntity",
            c => c.Reviews.AsNoTracking().Select(r => new { r.Stars, r.Product }).ToList().Count(r => r.Product != null)),
        new("nonscalar", "ProjectCorrelatedMax",
            c => c.Categories.AsNoTracking().Select(x => new { x.Name, N = x.Articles.Max(a => a.Views) }).ToList().Sum(r => r.N)),
        new("relations", "IncludeFiltered",
            c => Orders(c).Where(o => o.Shipping.Address.Zip < 10500).Include(o => o.Account).ToList().Count(o => o.Account != null)) { UsesOrders = true },
        new("relations", "NavigationProject",
            c => c.Reviews.AsNoTracking().Select(r => new { r.Stars, r.Product!.Title }).ToList().Count),
        new("relations", "ExplicitJoin",
            c => Orders(c).Join(c.Accounts.AsNoTracking(), o => o.AccountId, a => a.Id, (o, a) => new { o.Code, a.Name }).ToList().Count) { UsesOrders = true },
        new("includes", "CollectionInclude",
            c => c.Categories.AsNoTracking().Include(x => x.Articles).ToList().Sum(x => x.Articles.Count)),
        new("includes", "CollectionIncludeTracked",
            c => c.Categories.Include(x => x.Articles).ToList().Sum(x => x.Articles.Count)),
        new("includes", "CollectionIncludeFiltered",
            c => c.Categories.AsNoTracking().Where(x => x.Rank < 50).Include(x => x.Articles).ToList().Sum(x => x.Articles.Count)),
        new("includes", "ThenInclude",
            c => c.Categories.AsNoTracking().Include(x => x.Articles).ThenInclude(a => a.Author)
                .ToList().Sum(x => x.Articles.Count(a => a.Author != null))),
        new("includes", "MultipleReferenceIncludes",
            c => c.Articles.AsNoTracking().Include(a => a.Category).Include(a => a.Author)
                .ToList().Count(a => a.Category != null && a.Author != null)),
        new("includes", "ReferenceIncludeTracked",
            c => c.Articles.Include(a => a.Author).ToList().Count(a => a.Author != null)),
        new("includes", "IncludePaged",
            c => c.Articles.AsNoTracking().OrderBy(a => a.Views).ThenBy(a => a.Id).Skip(1000).Take(100).Include(a => a.Author)
                .ToList().Count(a => a.Author != null)),
        new("includes", "CollectionCountProject",
            c => c.Categories.AsNoTracking().Select(x => new { x.Name, N = x.Articles.Count }).ToList().Sum(r => r.N)),
        new("tracking", "SelectiveUntracked",
            c => Flat(c).Where(f => f.Count < 1000).ToList().Count),
        new("tracking", "SelectiveTracked",
            c => c.FlatItems.Where(f => f.Count < 1000).ToList().Count),
    ];
}
