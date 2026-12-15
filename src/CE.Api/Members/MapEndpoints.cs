using CE.Api.Admin;
using CE.Api.Domain;
using MongoDB.Bson;
using MongoDB.Driver;

namespace CE.Api.Members;

/// <summary>Interactive manufacturers map data (paid members and the admin dashboard share it).
/// Where a brand is sold = availability rows (from the catalogue import) plus any place it has a price for.
/// Prices: latest day up to today in the chosen scope (governorate, or one administrative area), with the previous day for the change.</summary>
public static class MapEndpoints
{
    const int Window = 45; // days of price history that are read per request
    record Pr(decimal Low, decimal High, string Date, DateTime UpdatedAt, decimal? PrevAvg)
    {
        public decimal Avg => Math.Round((Low + High) / 2, 0);
        public object Dto => new { low = Low, high = High, avg = Avg, date = Date, updatedAt = UpdatedAt, prevAvg = PrevAvg, change = PrevAvg is null ? (decimal?)null : Avg - PrevAvg, changePct = PrevAvg is null or 0 ? (decimal?)null : Math.Round((Avg - PrevAvg.Value) / PrevAvg.Value * 100, 2) };
    }
    record Loc(string T, string G, string? A);

    static string N(Localized l, string lang) => lang == "en" && !string.IsNullOrWhiteSpace(l.En) ? l.En : l.Ar;

    static List<Loc> Locations(IMongoDatabase db)
    {
        var a = db.GetCollection<Availability>("availability").Find(_ => true).ToList().Select(x => new Loc(x.TradeNameId, x.GovernorateId, x.AreaId));
        var p = db.GetCollection<BsonDocument>("prices").Aggregate().Match(new BsonDocument("Deleted", false))
            .Group(new BsonDocument { { "_id", new BsonDocument { { "t", "$TradeNameId" }, { "g", "$GovernorateId" }, { "a", "$AreaId" } } } }).ToList()
            .Select(d => d["_id"].AsBsonDocument).Select(d => new Loc(d["t"].AsString, d["g"].AsString, d["a"].IsBsonNull ? null : d["a"].AsString));
        return a.Concat(p).Distinct().ToList();
    }

    /// <summary>The price of one trade name in a scope on its latest day, plus the previous day's average.</summary>
    static Pr? Pick(List<PriceEntry> rows, string? area)
    {
        var mine = area is null ? (rows.Any(r => r.AreaId is null) ? rows.Where(r => r.AreaId is null).ToList() : rows) : rows.Where(r => r.AreaId == area).ToList();
        if (mine.Count == 0) return null;
        var days = mine.GroupBy(r => r.Date).OrderByDescending(g => g.Key).ToList();
        Pr Day(IGrouping<DateOnly, PriceEntry> g) => new((decimal)g.Average(x => x.Low), (decimal)g.Average(x => x.High), g.Key.ToString("yyyy-MM-dd"), g.Max(x => x.UpdatedAt), null);
        var last = Day(days[0]);
        return days.Count > 1 ? last with { PrevAvg = Day(days[1]).Avg } : last;
    }

    static List<PriceEntry> Recent(IMongoDatabase db, DateOnly today, string? governorate = null, IEnumerable<string>? tradeNames = null)
    {
        var f = Builders<PriceEntry>.Filter.Where(x => !x.Deleted && x.Date <= today && x.Date >= today.AddDays(-Window));
        if (governorate is not null) f &= Builders<PriceEntry>.Filter.Eq(x => x.GovernorateId, governorate);
        if (tradeNames is not null) f &= Builders<PriceEntry>.Filter.In(x => x.TradeNameId, tradeNames);
        return db.GetCollection<PriceEntry>("prices").Find(f).ToList();
    }

    /// <summary>All-Egypt price of a trade name: average of the latest price in each governorate.</summary>
    static Pr? Nation(List<PriceEntry> r)
    {
        var per = r.GroupBy(x => x.GovernorateId).Select(gg => Pick(gg.ToList(), null)).Where(x => x is not null).Select(x => x!).ToList();
        if (per.Count == 0) return null;
        return new Pr(Math.Round(per.Average(x => x.Low), 0), Math.Round(per.Average(x => x.High), 0), per.Max(x => x.Date), per.Max(x => x.UpdatedAt), per.All(x => x.PrevAvg is not null) ? Math.Round(per.Average(x => x.PrevAvg!.Value), 0) : null);
    }

    /// <summary>Registers the three endpoints on a group; <paramref name="guard"/> adds the member or admin authorisation.</summary>
    public static void Map(RouteGroupBuilder g, Func<RouteHandlerBuilder, RouteHandlerBuilder> guard)
    {
        // all governorates: how many producers / brands, average price today (colours the map)
        guard(g.MapGet("/overview", (IMongoDatabase db, string lang = "ar") =>
        {
            var today = PriceEndpoints.Today();
            var tns = db.GetCollection<TradeName>("tradeNames").Find(x => x.Active).ToList().ToDictionary(x => x.Id);
            var producers = db.GetCollection<Producer>("producers").Find(x => x.Active).ToList().ToDictionary(x => x.Id);
            var locs = Locations(db).Where(l => tns.TryGetValue(l.T, out var t) && producers.ContainsKey(t.ProducerId)).ToList();
            var prices = Recent(db, today).GroupBy(p => (p.TradeNameId, p.GovernorateId)).ToDictionary(x => x.Key, x => Pick(x.ToList(), null));
            var govs = db.GetCollection<Governorate>("governorates").Find(x => x.Active).ToList();
            var areas = db.GetCollection<Area>("areas").Find(x => x.Active).ToList();
            var lastDay = prices.Values.Where(p => p is not null).Select(p => p!.Date).DefaultIfEmpty(null).Max();
            var perProducer = locs.GroupBy(l => tns[l.T].ProducerId).ToDictionary(x => x.Key, x => (brands: x.Select(l => l.T).Distinct().Count(), govs: x.Select(l => l.G).Distinct().Count()));
            return new
            {
                updated = lastDay,
                producers = producers.Values.Where(p => perProducer.ContainsKey(p.Id)).OrderBy(p => p.Name.Ar).Select(p => new { id = p.Id, slug = p.Slug, name = N(p.Name, lang), logo = p.LogoUrl, brands = perProducer[p.Id].brands, governorates = perProducer[p.Id].govs }),
                governorates = govs.Select(gv =>
                {
                    var here = locs.Where(l => l.G == gv.Id).ToList(); var ids = here.Select(l => l.T).Distinct().ToList();
                    var pr = ids.Select(t => prices.GetValueOrDefault((t, gv.Id))).Where(p => p is not null).Select(p => p!).ToList();
                    return new { id = gv.Id, iso = gv.Iso, slug = gv.Slug, name = N(gv.Name, lang), producers = ids.Select(t => tns[t].ProducerId).Distinct().Count(), brands = ids.Count, priced = pr.Count,
                        avg = pr.Count == 0 ? (decimal?)null : Math.Round(pr.Average(p => p.Avg), 0), areas = areas.Count(a => a.GovernorateId == gv.Id),
                        list = ids.Select(t => tns[t].ProducerId).Distinct().Select(i => producers[i]).OrderBy(p => p.Name.Ar).Select(p => new { id = p.Id, name = N(p.Name, lang), logo = p.LogoUrl }) };
                }),
            };
        }));

        // one governorate (optionally one administrative area): its areas and every producer sold there, with logo and price summary
        guard(g.MapGet("/region", (IMongoDatabase db, string governorate, string? area, string lang = "ar") =>
        {
            var gv = db.GetCollection<Governorate>("governorates").Find(x => x.Id == governorate && x.Active).FirstOrDefault();
            if (gv is null) return Results.NotFound();
            var today = PriceEndpoints.Today();
            var tns = db.GetCollection<TradeName>("tradeNames").Find(x => x.Active).ToList().ToDictionary(x => x.Id);
            var producers = db.GetCollection<Producer>("producers").Find(x => x.Active).ToList().ToDictionary(x => x.Id);
            var prods = db.GetCollection<Product>("products").Find(_ => true).ToList().ToDictionary(x => x.Id);
            var inGov = Locations(db).Where(l => l.G == governorate && tns.TryGetValue(l.T, out var t) && producers.ContainsKey(t.ProducerId)).ToList();
            var here = area is null ? inGov : inGov.Where(l => l.A == area).ToList();
            var rows = Recent(db, today, governorate).GroupBy(p => p.TradeNameId).ToDictionary(x => x.Key, x => x.ToList());
            var areas = db.GetCollection<Area>("areas").Find(a => a.GovernorateId == governorate && a.Active).ToList()
                .Select(a => { var ls = inGov.Where(l => l.A == a.Id).ToList(); return new { id = a.Id, name = N(a.Name, lang), brands = ls.Select(l => l.T).Distinct().Count(), producers = ls.Select(l => tns[l.T].ProducerId).Distinct().Count() }; });
            var list = here.Select(l => l.T).Distinct().GroupBy(t => tns[t].ProducerId).Select(pg =>
            {
                var p = producers[pg.Key];
                var pr = pg.Select(t => rows.TryGetValue(t, out var r) ? Pick(r, area) : null).Where(x => x is not null).Select(x => x!).ToList();
                return new
                {
                    id = p.Id, slug = p.Slug, name = N(p.Name, lang), logo = p.LogoUrl, brands = pg.Count(), priced = pr.Count,
                    products = pg.Select(t => N(prods[tns[t].ProductId].Name, lang)).Distinct().OrderBy(x => x).ToList(),
                    avg = pr.Count == 0 ? (decimal?)null : Math.Round(pr.Average(x => x.Avg), 0), min = pr.Count == 0 ? (decimal?)null : pr.Min(x => x.Low), max = pr.Count == 0 ? (decimal?)null : pr.Max(x => x.High),
                };
            }).OrderByDescending(x => x.brands).ThenBy(x => x.name).ToList();
            return Results.Ok(new { governorate = new { gv.Id, gv.Iso, name = N(gv.Name, lang) }, area, areas, producers = list });
        }));

        // full details of one producer in a scope: every product/brand with its price, change and recent history
        guard(g.MapGet("/producer/{id}", (IMongoDatabase db, string id, string? governorate, string? area, string lang = "ar") =>
        {
            var p = db.GetCollection<Producer>("producers").Find(x => x.Id == id && x.Active).FirstOrDefault();
            if (p is null) return Results.NotFound();
            var today = PriceEndpoints.Today();
            var tns = db.GetCollection<TradeName>("tradeNames").Find(x => x.ProducerId == id).ToList();
            var ids = tns.Select(t => t.Id).ToHashSet();
            var prods = db.GetCollection<Product>("products").Find(_ => true).ToList().ToDictionary(x => x.Id);
            var govs = db.GetCollection<Governorate>("governorates").Find(_ => true).ToList().ToDictionary(x => x.Id);
            var locs = Locations(db).Where(l => ids.Contains(l.T)).ToList();
            var inScope = governorate is null ? ids : (area is null ? locs.Where(l => l.G == governorate) : locs.Where(l => l.G == governorate && l.A == area)).Select(l => l.T).ToHashSet(); // all of Egypt lists every trade name of the producer
            var rows = Recent(db, today, governorate, ids);
            var byT = rows.GroupBy(r => r.TradeNameId).ToDictionary(x => x.Key, x => x.ToList());

            object Item(TradeName t)
            {
                var r = byT.GetValueOrDefault(t.Id) ?? [];
                // scope without a governorate = all of Egypt: average of the latest price per governorate
                var pr = governorate is not null ? Pick(r, area) : Nation(r);
                var scoped = governorate is null ? r : r.Where(x => x.GovernorateId == governorate && (area is null || x.AreaId == area)).ToList();
                var spark = scoped.GroupBy(x => x.Date).OrderBy(x => x.Key).Select(x => new { date = x.Key.ToString("yyyy-MM-dd"), avg = Math.Round(x.Average(y => (y.Low + y.High) / 2), 0) });
                var pd = prods.GetValueOrDefault(t.ProductId);
                return new { id = t.Id, name = N(t.Name, lang), product = pd is null ? null : new { pd.Id, name = N(pd.Name, lang) }, grade = t.Grade, strength = t.Strength, active = t.Active, price = pr?.Dto, spark };
            }

            var items = tns.Where(t => inScope.Contains(t.Id)).OrderByDescending(t => t.Active).ThenBy(t => prods.GetValueOrDefault(t.ProductId)?.Name.Ar).ThenBy(t => t.Name.Ar).Select(Item).ToList();
            var elsewhere = locs.GroupBy(l => l.G).Where(x => govs.ContainsKey(x.Key)).Select(x => new { id = x.Key, name = N(govs[x.Key].Name, lang), brands = x.Select(l => l.T).Distinct().Count() }).OrderBy(x => x.name).ToList();
            return Results.Ok(new { producer = new { p.Id, p.Slug, name = N(p.Name, lang), logo = p.LogoUrl }, scope = new { governorate = governorate is null ? null : govs.GetValueOrDefault(governorate) is { } gg ? N(gg.Name, lang) : null, area }, items, elsewhere });
        }));
    }
}
