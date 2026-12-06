using CE.Api.Domain;
using CE.Api.Members;
using MongoDB.Driver;

namespace CE.Api.Admin;

/// <summary>Analytics tab (view-only): trend/volatility/forecast, anomalies, regional spread, producer ranking, correlation, seasonality, data health.
/// Statistics are descriptive; the forecast is a simple OLS trend with a prediction band, not financial advice.</summary>
public static class AnalyticsEndpoints
{
    record D(DateOnly Date, string Product, string Producer, string Gov, string TradeName, decimal Mid, decimal Low, decimal High);

    static bool Day(string? s, out DateOnly d) => DateOnly.TryParseExact(s, "yyyy-MM-dd", out d);
    static string? N(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    static List<D> Load(IMongoDatabase db, DateOnly from, DateOnly to, string? product, string? gov, string? producer = null)
    {
        var tns = db.GetCollection<TradeName>("tradeNames").Find(_ => true).ToList().ToDictionary(x => x.Id); // stopped names included: history is never filtered on Active
        return db.GetCollection<PriceEntry>("prices").Find(x => !x.Deleted).ToList()
            .Where(p => p.Date >= from && p.Date <= to && tns.ContainsKey(p.TradeNameId) && (gov == null || p.GovernorateId == gov))
            .Select(p => (p, t: tns[p.TradeNameId])).Where(x => (product == null || x.t.ProductId == product) && (producer == null || x.t.ProducerId == producer))
            .Select(x => new D(x.p.Date, x.t.ProductId, x.t.ProducerId, x.p.GovernorateId, x.t.Id, (x.p.Low + x.p.High) / 2, x.p.Low, x.p.High)).ToList();
    }

    // ---- statistics helpers (double precision, no external packages) ----
    static double Mean(IReadOnlyList<double> v) => v.Count == 0 ? 0 : v.Average();
    static double Std(IReadOnlyList<double> v) { if (v.Count < 2) return 0; var m = Mean(v); return Math.Sqrt(v.Sum(x => (x - m) * (x - m)) / (v.Count - 1)); }
    static double Pct(IReadOnlyList<double> sorted, double p) { if (sorted.Count == 0) return 0; var i = p * (sorted.Count - 1); var lo = (int)Math.Floor(i); var hi = (int)Math.Ceiling(i); return sorted[lo] + (sorted[hi] - sorted[lo]) * (i - lo); }
    static double R(double v) => Math.Round(v, 2);
    static double? Corr(IReadOnlyList<double> a, IReadOnlyList<double> b)
    {
        if (a.Count < 5 || a.Count != b.Count) return null;
        double ma = Mean(a), mb = Mean(b), sa = 0, sb = 0, sab = 0;
        for (var i = 0; i < a.Count; i++) { sa += (a[i] - ma) * (a[i] - ma); sb += (b[i] - mb) * (b[i] - mb); sab += (a[i] - ma) * (b[i] - mb); }
        return sa == 0 || sb == 0 ? null : R(sab / Math.Sqrt(sa * sb));
    }
    /// <summary>Daily average of mids, ascending by date.</summary>
    static List<(DateOnly Date, double Avg)> Daily(IEnumerable<D> rows) =>
        rows.GroupBy(r => r.Date).OrderBy(g => g.Key).Select(g => (g.Key, (double)g.Average(r => r.Mid))).ToList();

    static (DateOnly f, DateOnly t)? Range(string? from, string? to)
    {
        if (!Day(from, out var f) || !Day(to, out var t) || t < f || t > PriceEndpoints.Today() || t.DayNumber - f.DayNumber > 1100) return null;
        return (f, t);
    }

    static IResult Overview(IMongoDatabase db, string from, string to, string? productId, string? governorateId, bool admin)
        {
            if (Range(from, to) is not { } rg) return Results.BadRequest(new { error = "bad_range" });
            var daily = Daily(Load(db, rg.f, rg.t, N(productId), N(governorateId)));
            if (daily.Count == 0) return Results.Ok(new { empty = true });
            var vals = daily.Select(d => d.Avg).ToList();
            double[] MA(int w) => vals.Select((_, i) => Mean(vals.Skip(Math.Max(0, i - w + 1)).Take(Math.Min(w, i + 1)).ToList())).ToArray();
            var ma7 = MA(7); var ma30 = MA(30);
            // daily % changes between consecutive price days
            var chg = new List<(DateOnly Date, double Pct, double Abs)>();
            for (var i = 1; i < daily.Count; i++) if (daily[i - 1].Avg > 0) chg.Add((daily[i].Date, (daily[i].Avg / daily[i - 1].Avg - 1) * 100, daily[i].Avg - daily[i - 1].Avg));
            var cp = chg.Select(c => c.Pct).ToList(); var sd = Std(cp); var mc = Mean(cp);
            // OLS trend on day index (calendar days since start), R^2, 14-day forecast with a 95% prediction band
            var x0 = daily[0].Date.DayNumber; var xs = daily.Select(d => (double)(d.Date.DayNumber - x0)).ToList();
            double mx = Mean(xs), my = Mean(vals), sxx = xs.Sum(x => (x - mx) * (x - mx)), sxy = xs.Zip(vals, (x, y) => (x - mx) * (y - my)).Sum();
            double slope = sxx == 0 ? 0 : sxy / sxx, icpt = my - slope * mx;
            var res = xs.Select((x, i) => vals[i] - (icpt + slope * x)).ToList();
            double sse = res.Sum(e => e * e), sst = vals.Sum(y => (y - my) * (y - my)), r2 = sst == 0 ? 0 : 1 - sse / sst;
            double se = daily.Count > 2 ? Math.Sqrt(sse / (daily.Count - 2)) : 0;
            var last = daily[^1].Date; var forecast = new List<object>();
            if (daily.Count >= 5)
                for (var k = 1; k <= 14; k++)
                {
                    var x = (double)(last.DayNumber + k - x0); var yhat = icpt + slope * x;
                    var half = 1.96 * se * Math.Sqrt(1 + 1.0 / daily.Count + (x - mx) * (x - mx) / (sxx == 0 ? 1 : sxx));
                    forecast.Add(new { date = last.AddDays(k).ToString("yyyy-MM-dd"), value = R(yhat), lower = R(yhat - half), upper = R(yhat + half) });
                }
            var sorted = vals.OrderBy(v => v).ToList();
            var minI = vals.IndexOf(vals.Min()); var maxI = vals.IndexOf(vals.Max());
            // anomalies: |z| >= 3 on daily % change, or a single-day move above 10%
            var anomalies = chg.Where(c => (sd > 0 && Math.Abs((c.Pct - mc) / sd) >= 3) || Math.Abs(c.Pct) > 10)
                .OrderByDescending(c => Math.Abs(c.Pct)).Take(15).Select(c => new { date = c.Date.ToString("yyyy-MM-dd"), pct = R(c.Pct), abs = R(c.Abs), z = sd > 0 ? R((c.Pct - mc) / sd) : 0 }).ToList();
            // seasonality: average of daily averages per calendar month, indexed to the overall mean (100 = typical)
            var months = daily.GroupBy(d => d.Date.Month).OrderBy(x => x.Key).Select(x => new { month = x.Key, avg = R(x.Average(d => d.Avg)), index = R(x.Average(d => d.Avg) / my * 100), days = x.Count() }).ToList();
            return Results.Ok(new
            {
                empty = false,
                series = daily.Select((d, i) => new { date = d.Date.ToString("yyyy-MM-dd"), avg = R(d.Avg), ma7 = R(ma7[i]), ma30 = R(ma30[i]) }),
                stats = new
                {
                    days = daily.Count, current = R(vals[^1]), first = R(vals[0]), changePct = R((vals[^1] / vals[0] - 1) * 100), mean = R(my), median = R(Pct(sorted, .5)), std = R(Std(vals)),
                    p10 = R(Pct(sorted, .1)), p90 = R(Pct(sorted, .9)), min = R(vals.Min()), minDate = daily[minI].Date.ToString("yyyy-MM-dd"), max = R(vals.Max()), maxDate = daily[maxI].Date.ToString("yyyy-MM-dd"),
                    volatilityPct = R(sd), meanDailyChangePct = R(mc), biggestRisePct = cp.Count > 0 ? R(cp.Max()) : 0, biggestFallPct = cp.Count > 0 ? R(cp.Min()) : 0,
                    upDays = cp.Count(c => c > 0), downDays = cp.Count(c => c < 0), flatDays = cp.Count(c => c == 0),
                },
                trend = new { slopePerDay = R(slope), slopePerMonth = R(slope * 30), r2 = R(r2), resultStd = R(se), direction = Math.Abs(slope * 30) < 0.005 * my ? "flat" : slope > 0 ? "up" : "down" },
                forecast, anomalies = admin ? anomalies : [], seasonality = months,
            });
        }

    static IResult Regions(IMongoDatabase db, string from, string to, string productId)
        {
            if (Range(from, to) is not { } rg) return Results.BadRequest(new { error = "bad_range" });
            var rows = Load(db, rg.f, rg.t, productId, null); if (rows.Count == 0) return Results.Ok(new { empty = true });
            var nat = rows.Average(r => (double)r.Mid);
            var govs = db.GetCollection<Governorate>("governorates").Find(_ => true).ToList().ToDictionary(x => x.Id);
            var list = rows.GroupBy(r => r.Gov).Select(grp =>
            {
                var d = Daily(grp); var v = d.Select(x => x.Avg).ToList(); var ch = new List<double>();
                for (var i = 1; i < v.Count; i++) if (v[i - 1] > 0) ch.Add((v[i] / v[i - 1] - 1) * 100);
                return new { id = grp.Key, name = govs.GetValueOrDefault(grp.Key)?.Name.Ar ?? grp.Key, avg = R(v.Average()), vsNationalPct = R((v.Average() / nat - 1) * 100), changePct = R((v[^1] / v[0] - 1) * 100), volatilityPct = R(Std(ch)), min = R((double)grp.Min(r => r.Low)), max = R((double)grp.Max(r => r.High)), days = d.Count };
            }).OrderByDescending(x => x.avg).ToList();
            return Results.Ok(new { empty = false, national = R(nat), spread = list.Count > 0 ? R(list.Max(x => x.avg) - list.Min(x => x.avg)) : 0, regions = list });
        }

    static IResult Producers(IMongoDatabase db, string from, string to, string productId, string? governorateId)
        {
            if (Range(from, to) is not { } rg) return Results.BadRequest(new { error = "bad_range" });
            var rows = Load(db, rg.f, rg.t, productId, N(governorateId)); if (rows.Count == 0) return Results.Ok(new { empty = true });
            var mkt = rows.Average(r => (double)r.Mid);
            var prods = db.GetCollection<Producer>("producers").Find(_ => true).ToList().ToDictionary(x => x.Id);
            var list = rows.GroupBy(r => r.Producer).Select(grp =>
            {
                var d = Daily(grp); var v = d.Select(x => x.Avg).ToList();
                return new { id = grp.Key, name = prods.GetValueOrDefault(grp.Key)?.Name.Ar ?? grp.Key, avg = R(v.Average()), vsMarketPct = R((v.Average() / mkt - 1) * 100), changePct = R((v[^1] / v[0] - 1) * 100), min = R((double)grp.Min(r => r.Low)), max = R((double)grp.Max(r => r.High)), days = d.Count };
            }).OrderBy(x => x.avg).Select((x, i) => new { rank = i + 1, x.id, x.name, x.avg, x.vsMarketPct, x.changePct, x.min, x.max, x.days }).ToList();
            return Results.Ok(new { empty = false, market = R(mkt), producers = list });
        }

    static IResult Correlation(IMongoDatabase db, string from, string to, string? governorateId)
        {
            if (Range(from, to) is not { } rg) return Results.BadRequest(new { error = "bad_range" });
            var rows = Load(db, rg.f, rg.t, null, N(governorateId));
            var prods = db.GetCollection<Product>("products").Find(_ => true).ToList();
            var by = prods.Select(p => (p, d: Daily(rows.Where(r => r.Product == p.Id)).ToDictionary(x => x.Date, x => x.Avg))).Where(x => x.d.Count >= 5).ToList();
            var matrix = by.Select(a => by.Select(b =>
            {
                var common = a.d.Keys.Intersect(b.d.Keys).OrderBy(k => k).ToList();
                return new { r = a.p.Id == b.p.Id ? (double?)1 : Corr(common.Select(k => a.d[k]).ToList(), common.Select(k => b.d[k]).ToList()), n = common.Count };
            }).ToList()).ToList();
            return Results.Ok(new { products = by.Select(x => new { x.p.Id, name = x.p.Name.Ar }), matrix });
        }

    /// <summary>Member version (subscribers only): same statistics minus the admin-only data-entry anomaly list.</summary>
    public static void MapMemberAnalytics(this RouteGroupBuilder g)
    {
        g.MapGet("/analytics/overview", (IMongoDatabase db, string from, string to, string? productId, string? governorateId) => Overview(db, from, to, productId, governorateId, false)).NeedMember(true);
        g.MapGet("/analytics/regions", (IMongoDatabase db, string from, string to, string productId) => Regions(db, from, to, productId)).NeedMember(true);
        g.MapGet("/analytics/producers", (IMongoDatabase db, string from, string to, string productId, string? governorateId) => Producers(db, from, to, productId, governorateId)).NeedMember(true);
        g.MapGet("/analytics/correlation", (IMongoDatabase db, string from, string to, string? governorateId) => Correlation(db, from, to, governorateId)).NeedMember(true);
    }

    public static void MapAdminAnalytics(this WebApplication app)
    {
        var g = app.MapGroup("/api/admin/analytics");




        // Pearson correlation of products' daily average prices over the days both have a price

        g.MapGet("/overview", (IMongoDatabase db, string from, string to, string? productId, string? governorateId) => Overview(db, from, to, productId, governorateId, true)).Need("analytics");
        g.MapGet("/regions", (IMongoDatabase db, string from, string to, string productId) => Regions(db, from, to, productId)).Need("analytics");
        g.MapGet("/producers", (IMongoDatabase db, string from, string to, string productId, string? governorateId) => Producers(db, from, to, productId, governorateId)).Need("analytics");
        g.MapGet("/correlation", (IMongoDatabase db, string from, string to, string? governorateId) => Correlation(db, from, to, governorateId)).Need("analytics");

        // data health: is the price table complete and fresh?
        g.MapGet("/health", (IMongoDatabase db) =>
        {
            var today = PriceEndpoints.Today();
            var tns = db.GetCollection<TradeName>("tradeNames").Find(x => x.Active).ToList();
            var prices = db.GetCollection<PriceEntry>("prices").Find(x => !x.Deleted).ToList();
            var latest = prices.GroupBy(p => (p.TradeNameId, p.GovernorateId, p.AreaId)).Select(grp => (grp.Key, last: grp.Max(x => x.Date))).ToList();
            var govs = db.GetCollection<Governorate>("governorates").Find(x => x.Active).ToList();
            var names = tns.ToDictionary(x => x.Id, x => x.Name.Ar); var gn = govs.ToDictionary(x => x.Id, x => x.Name.Ar);
            var live = latest.Where(l => names.ContainsKey(l.Key.TradeNameId)).ToList();
            var edits30 = prices.Count(p => p.Edits.Any(e => e.At >= DateTime.UtcNow.AddDays(-30)));
            return Results.Ok(new
            {
                today = today.ToString("yyyy-MM-dd"), activeTradeNames = tns.Count, priceRows = live.Count,
                updatedToday = live.Count(l => l.last == today), stale3 = live.Count(l => today.DayNumber - l.last.DayNumber >= 3), stale7 = live.Count(l => today.DayNumber - l.last.DayNumber >= 7),
                editedLast30Days = edits30,
                staleList = live.Where(l => today.DayNumber - l.last.DayNumber >= 3).OrderBy(l => l.last).Take(20).Select(l => new { name = names[l.Key.TradeNameId], city = gn.GetValueOrDefault(l.Key.GovernorateId) ?? "", last = l.last.ToString("yyyy-MM-dd"), daysAgo = today.DayNumber - l.last.DayNumber }),
                coverage = govs.Select(gv => new { name = gv.Name.Ar, rows = live.Count(l => l.Key.GovernorateId == gv.Id), updatedToday = live.Count(l => l.Key.GovernorateId == gv.Id && l.last == today) }),
            });
        }).Need("analytics");
    }
}
