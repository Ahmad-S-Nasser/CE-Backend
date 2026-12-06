using CE.Api.Data;
using CE.Api.Domain;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace CE.Api.Admin;

public record PriceInput(string TradeNameId, string GovernorateId, string? AreaId, decimal High, decimal Low);
public record UpdateRequest(string TradeNameId, string GovernorateId, string? AreaId, string From, string? To, decimal High, decimal Low, List<string> SourceIds, string OnConflict, List<CityArea>? ApplyTo);
public record CityArea(string GovernorateId, string? AreaId);
public record BulkRequest(string Date, List<string> SourceIds, List<PriceInput> Items);
public record RangeBulkRequest(string From, string To, List<string> SourceIds, string OnConflict, List<PriceInput> Items);
public record DayPrice(string Date, string GovernorateId, string? AreaId, decimal High, decimal Low);
public record DaysBulkRequest(string TradeNameId, List<string> SourceIds, List<DayPrice> Items);
public record AddRequest(string ProductId, string ProducerId, List<Localized> Names, List<PriceInput> Cities, List<string> SourceIds, string? Date);
public record StopRequest(string? From, string? Reason, bool Cascade = true);

public static class PriceEndpoints
{
    static readonly TimeZoneInfo Cairo = Zone();
    static TimeZoneInfo Zone() { foreach (var id in new[] { "Africa/Cairo", "Egypt Standard Time" }) try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch { } return TimeZoneInfo.Utc; }
    public static DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Cairo));

    static bool TryDate(string? s, out DateOnly d) => DateOnly.TryParseExact(s, "yyyy-MM-dd", out d);

    /// <summary>high/low > 0, low <= high, at least one known source. Returns an error code or null.</summary>
    static string? Validate(decimal high, decimal low, List<string> sources, IMongoDatabase db)
    {
        if (high <= 0 || low <= 0) return "price_positive";
        if (low > high) return "low_gt_high";
        if (sources is null || sources.Count == 0) return "source_required";
        var known = db.GetCollection<Source>("sources").CountDocuments(s => sources.Contains(s.Id));
        return known != sources.Distinct().Count() ? "source_unknown" : null;
    }

    sealed record Applied(int Created, int Replaced, int Skipped);

    /// <summary>One price per (tradeName, city, area-or-null, day). Replace keeps the old value in the edit log; skip leaves it.</summary>
    static Applied Apply(IMongoDatabase db, PriceInput p, List<DateOnly> days, List<string> sources, bool replace, AdminUser user)
    {
        var col = db.GetCollection<PriceEntry>("prices");
        var existing = col.Find(x => x.TradeNameId == p.TradeNameId && x.GovernorateId == p.GovernorateId && x.AreaId == p.AreaId).ToList();
        int created = 0, replaced = 0, skipped = 0;
        foreach (var day in days)
        {
            var cur = existing.FirstOrDefault(x => x.Date == day);
            if (cur is null)
            {
                col.InsertOne(new PriceEntry { Id = Guid.NewGuid().ToString("N"), TradeNameId = p.TradeNameId, GovernorateId = p.GovernorateId, AreaId = p.AreaId, Date = day, High = p.High, Low = p.Low, UpdatedAt = DateTime.UtcNow, SourceIds = sources, UpdatedBy = user.Id });
                created++;
            }
            else if (!replace && !cur.Deleted) skipped++;
            else
            {
                cur.Edits.Add(new PriceEdit { High = cur.High, Low = cur.Low, At = cur.UpdatedAt, By = cur.UpdatedBy });
                cur.High = p.High; cur.Low = p.Low; cur.SourceIds = sources; cur.UpdatedAt = DateTime.UtcNow; cur.UpdatedBy = user.Id; cur.Deleted = false;
                col.ReplaceOne(x => x.Id == cur.Id, cur);
                replaced++;
            }
        }
        return new(created, replaced, skipped);
    }

    static List<DateOnly> Days(DateOnly from, DateOnly to) { var l = new List<DateOnly>(); for (var d = from; d <= to; d = d.AddDays(1)) l.Add(d); return l; }

    public static void MapAdminPrices(this WebApplication app)
    {
        var g = app.MapGroup("/api/admin");

        g.MapGet("/lookups", (IMongoDatabase db) => new
        {
            products = db.GetCollection<Product>("products").Find(_ => true).ToList(),
            producers = db.GetCollection<Producer>("producers").Find(_ => true).ToList(),
            governorates = db.GetCollection<Governorate>("governorates").Find(_ => true).ToList(),
            areas = db.GetCollection<Area>("areas").Find(_ => true).ToList(),
            sources = db.GetCollection<Source>("sources").Find(_ => true).ToList(),
            tradeNames = db.GetCollection<TradeName>("tradeNames").Find(_ => true).ToList(),
        }).Need("prices");

        // --- list: one row per (trade name, city, area) with its latest price ---
        g.MapGet("/prices", (IMongoDatabase db, string? product, string? producer, string? governorate, string? area, string? status, string? q, int page = 1, int pageSize = 20) =>
        {
            var latest = db.GetCollection<BsonDocument>("prices").Aggregate()
                .Match(new BsonDocument("Deleted", false))
                .Sort(new BsonDocument("Date", -1))
                .Group(new BsonDocument { { "_id", new BsonDocument { { "t", "$TradeNameId" }, { "g", "$GovernorateId" }, { "a", "$AreaId" } } }, { "doc", new BsonDocument("$first", "$$ROOT") } })
                .ToList()
                .Select(d => BsonSerializer.Deserialize<PriceEntry>(d["doc"].AsBsonDocument)).ToList();
            var tns = db.GetCollection<TradeName>("tradeNames").Find(_ => true).ToDictionary_(x => x.Id);
            var prods = db.GetCollection<Product>("products").Find(_ => true).ToDictionary_(x => x.Id);
            var cos = db.GetCollection<Producer>("producers").Find(_ => true).ToDictionary_(x => x.Id);
            var govs = db.GetCollection<Governorate>("governorates").Find(_ => true).ToDictionary_(x => x.Id);
            var areas = db.GetCollection<Area>("areas").Find(_ => true).ToDictionary_(x => x.Id);

            var rows = latest.Where(p => tns.ContainsKey(p.TradeNameId)).Select(p =>
            {
                var tn = tns[p.TradeNameId]; prods.TryGetValue(tn.ProductId, out var pr); cos.TryGetValue(tn.ProducerId, out var co);
                govs.TryGetValue(p.GovernorateId, out var gv); Area? ar = p.AreaId is null ? null : areas.GetValueOrDefault(p.AreaId);
                return new
                {
                    tradeNameId = tn.Id, name = tn.Name, productId = tn.ProductId, product = pr?.Name, producerId = tn.ProducerId, producer = co?.Name,
                    governorateId = p.GovernorateId, governorate = gv?.Name, areaId = p.AreaId, area = ar?.Name,
                    high = p.High, low = p.Low, date = p.Date.ToString("yyyy-MM-dd"), updatedAt = p.UpdatedAt, active = tn.Active && (pr?.Active ?? true),
                };
            }).Where(r =>
                (product is null || r.productId == product) && (producer is null || r.producerId == producer) &&
                (governorate is null || r.governorateId == governorate) && (area is null || (area == "none" ? r.areaId == null : r.areaId == area)) &&
                (status is null || (status == "active") == r.active) &&
                (string.IsNullOrWhiteSpace(q) || r.name!.Ar.Contains(q, StringComparison.OrdinalIgnoreCase) || r.name.En.Contains(q, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(r => r.date).ThenBy(r => r.name!.Ar).ToList();
            pageSize = Math.Clamp(pageSize, 5, 100); page = Math.Max(1, page);
            return new { total = rows.Count, page, pageSize, rows = rows.Skip((page - 1) * pageSize).Take(pageSize) };
        }).Need("prices");

        // --- update price: one day or a date range, optionally also for other city/area pairs of the same trade name ---
        g.MapPost("/prices/update", (HttpContext http, IMongoDatabase db, ICatalog cat, UpdateRequest r) =>
        {
            var (user, _) = http.Ctx();
            if (!TryDate(r.From, out var from)) return Results.BadRequest(new { error = "bad_date" });
            var to = from; if (r.To is not null && !TryDate(r.To, out to)) return Results.BadRequest(new { error = "bad_date" });
            if (to < from) return Results.BadRequest(new { error = "range_order" });
            if (to > Today()) return Results.BadRequest(new { error = "future_date" });
            if ((to.DayNumber - from.DayNumber) > 365) return Results.BadRequest(new { error = "range_too_long" });
            if (Validate(r.High, r.Low, r.SourceIds, db) is { } err) return Results.BadRequest(new { error = err });
            if (r.OnConflict is not ("replace" or "skip")) return Results.BadRequest(new { error = "on_conflict" });
            var tn = db.GetCollection<TradeName>("tradeNames").Find(x => x.Id == r.TradeNameId).FirstOrDefault();
            if (tn is null) return Results.NotFound();
            if (!tn.Active) return Results.BadRequest(new { error = "stopped" }); // stopped items are hidden from new data entry

            var days = Days(from, to);
            var targets = new List<CityArea> { new(r.GovernorateId, r.AreaId) };
            if (r.ApplyTo is not null) targets.AddRange(r.ApplyTo.Where(t => !(t.GovernorateId == r.GovernorateId && t.AreaId == r.AreaId)));
            int c = 0, rp = 0, sk = 0;
            foreach (var t in targets)
            {
                var a = Apply(db, new(r.TradeNameId, t.GovernorateId, t.AreaId, r.High, r.Low), days, r.SourceIds, r.OnConflict == "replace", user);
                c += a.Created; rp += a.Replaced; sk += a.Skipped;
            }
            cat.Invalidate();
            http.RequestServices.GetRequiredService<Access>().Audit(user, "price.update", "tradeName", r.TradeNameId, $"{from:yyyy-MM-dd}..{to:yyyy-MM-dd} {r.Low}-{r.High} targets={targets.Count} created={c} replaced={rp} skipped={sk}");
            return Results.Ok(new { created = c, replaced = rp, skipped = sk });
        }).Need("prices", "manage");

        // --- days that already have a price (dots on the calendar) ---
        g.MapGet("/prices/days", (IMongoDatabase db, string tradeNameId, string governorateId, string? areaId, string from, string to) =>
        {
            if (!TryDate(from, out var f) || !TryDate(to, out var t)) return Results.BadRequest(new { error = "bad_date" });
            var days = db.GetCollection<PriceEntry>("prices").Find(x => x.TradeNameId == tradeNameId && x.GovernorateId == governorateId && x.AreaId == areaId && !x.Deleted).ToList()
                .Where(x => x.Date >= f && x.Date <= t).Select(x => x.Date.ToString("yyyy-MM-dd"));
            return Results.Ok(days);
        }).Need("prices");

        // other city/area pairs that already carry this trade name (for "apply to other cities/areas")
        g.MapGet("/prices/combos", (IMongoDatabase db, string tradeNameId) =>
            db.GetCollection<PriceEntry>("prices").Find(x => x.TradeNameId == tradeNameId && !x.Deleted).ToList()
                .Select(x => new CityArea(x.GovernorateId, x.AreaId)).Distinct()).Need("prices");

        g.MapGet("/prices/history",(IMongoDatabase db, string tradeNameId, string governorateId, string? areaId, bool includeDeleted = false) =>
            db.GetCollection<PriceEntry>("prices").Find(x => x.TradeNameId == tradeNameId && x.GovernorateId == governorateId && x.AreaId == areaId).ToList()
                .Where(x => includeDeleted || !x.Deleted).OrderByDescending(x => x.Date)
                .Select(x => new { x.Id, date = x.Date.ToString("yyyy-MM-dd"), x.High, x.Low, x.UpdatedAt, x.Deleted, x.SourceIds, x.Edits })).Need("prices");

        g.MapPut("/prices/history/{id}", (HttpContext http, IMongoDatabase db, ICatalog cat, string id, PriceInput body) =>
        {
            var (user, _) = http.Ctx();
            var col = db.GetCollection<PriceEntry>("prices");
            var cur = col.Find(x => x.Id == id).FirstOrDefault();
            if (cur is null) return Results.NotFound();
            if (body.High <= 0 || body.Low <= 0 || body.Low > body.High) return Results.BadRequest(new { error = "low_gt_high" });
            cur.Edits.Add(new PriceEdit { High = cur.High, Low = cur.Low, At = cur.UpdatedAt, By = cur.UpdatedBy });
            cur.High = body.High; cur.Low = body.Low; cur.UpdatedAt = DateTime.UtcNow; cur.UpdatedBy = user.Id;
            col.ReplaceOne(x => x.Id == id, cur); cat.Invalidate();
            http.RequestServices.GetRequiredService<Access>().Audit(user, "price.history.edit", "price", id, $"{cur.Date:yyyy-MM-dd} {body.Low}-{body.High}");
            return Results.Ok();
        }).Need("priceHistory", "manage");

        g.MapDelete("/prices/history/{id}", (HttpContext http, IMongoDatabase db, ICatalog cat, string id) =>
        {
            var (user, _) = http.Ctx();
            var r = db.GetCollection<PriceEntry>("prices").UpdateOne(x => x.Id == id, Builders<PriceEntry>.Update.Set(x => x.Deleted, true));
            if (r.MatchedCount == 0) return Results.NotFound();
            cat.Invalidate();
            http.RequestServices.GetRequiredService<Access>().Audit(user, "price.history.delete", "price", id); // soft delete: can be shown/restored via "show deleted days"
            return Results.Ok();
        }).Need("priceHistory", "delete");

        // --- add prices: product + producer + repeatable trade names x cities (with optional area) ---
        g.MapPost("/prices/add", (HttpContext http, IMongoDatabase db, ICatalog cat, AddRequest r) =>
        {
            var (user, _) = http.Ctx();
            if (r.Names is null || r.Names.Count == 0 || r.Names.Any(n => string.IsNullOrWhiteSpace(n.Ar) || string.IsNullOrWhiteSpace(n.En))) return Results.BadRequest(new { error = "name_required" });
            if (r.Cities is null || r.Cities.Count == 0) return Results.BadRequest(new { error = "city_required" });
            if (db.GetCollection<Product>("products").Find(x => x.Id == r.ProductId && x.Active).FirstOrDefault() is null) return Results.BadRequest(new { error = "product_invalid" });
            if (db.GetCollection<Producer>("producers").Find(x => x.Id == r.ProducerId && x.Active).FirstOrDefault() is null) return Results.BadRequest(new { error = "producer_invalid" });
            var day = Today(); if (r.Date is not null && (!TryDate(r.Date, out day) || day > Today())) return Results.BadRequest(new { error = "future_date" });
            foreach (var c in r.Cities) if (Validate(c.High, c.Low, r.SourceIds, db) is { } err) return Results.BadRequest(new { error = err });
            var made = 0;
            foreach (var n in r.Names)
            {
                var tns = db.GetCollection<TradeName>("tradeNames");
                var tn = new TradeName { Id = Guid.NewGuid().ToString("N"), ProductId = r.ProductId, ProducerId = r.ProducerId, Name = n };
                tns.InsertOne(tn);
                foreach (var c in r.Cities) { Apply(db, c with { TradeNameId = tn.Id }, [day], r.SourceIds, true, user); made++; }
                http.RequestServices.GetRequiredService<Access>().Audit(user, "tradeName.create", "tradeName", tn.Id, n.Ar);
            }
            cat.Invalidate();
            return Results.Ok(new { prices = made });
        }).Need("prices", "manage");

        // --- bulk pricing: review (before/after, >10% warning) then save ---
        g.MapPost("/prices/bulk/review", (IMongoDatabase db, BulkRequest r) =>
        {
            if (!TryDate(r.Date, out var day) || day > Today()) return Results.BadRequest(new { error = "future_date" });
            var col = db.GetCollection<PriceEntry>("prices");
            var tn = db.GetCollection<TradeName>("tradeNames").Find(_ => true).ToDictionary_(x => x.Id);
            var rows = r.Items.Select(i =>
            {
                var hist = col.Find(x => x.TradeNameId == i.TradeNameId && x.GovernorateId == i.GovernorateId && x.AreaId == i.AreaId && !x.Deleted).ToList().Where(x => x.Date < day).OrderByDescending(x => x.Date).FirstOrDefault();
                decimal? prevMid = hist is null ? null : (hist.High + hist.Low) / 2; var mid = (i.High + i.Low) / 2;
                var pct = prevMid is null or 0 ? (decimal?)null : Math.Round((mid - prevMid.Value) / prevMid.Value * 100, 1);
                return new { i.TradeNameId, name = tn.GetValueOrDefault(i.TradeNameId)?.Name, i.GovernorateId, i.AreaId, beforeHigh = hist?.High, beforeLow = hist?.Low, afterHigh = i.High, afterLow = i.Low, diff = prevMid is null ? (decimal?)null : mid - prevMid, pct, warn = pct is not null && Math.Abs(pct.Value) > 10 };
            }).ToList();
            return Results.Ok(new { rows, warnings = rows.Count(x => x.warn) });
        }).Need("bulkPricing", "manage");

        g.MapPost("/prices/bulk", (HttpContext http, IMongoDatabase db, ICatalog cat, BulkRequest r) =>
        {
            var (user, _) = http.Ctx();
            if (!TryDate(r.Date, out var day) || day > Today()) return Results.BadRequest(new { error = "future_date" });
            if (r.Items is null || r.Items.Count == 0) return Results.BadRequest(new { error = "empty" });
            foreach (var i in r.Items) if (Validate(i.High, i.Low, r.SourceIds, db) is { } err) return Results.BadRequest(new { error = err, i.TradeNameId });
            var active = db.GetCollection<TradeName>("tradeNames").Find(x => x.Active).ToList().Select(x => x.Id).ToHashSet();
            if (r.Items.Any(i => !active.Contains(i.TradeNameId))) return Results.BadRequest(new { error = "stopped" });
            int c = 0, rp = 0;
            foreach (var i in r.Items) { var a = Apply(db, i, [day], r.SourceIds, true, user); c += a.Created; rp += a.Replaced; }
            cat.Invalidate();
            http.RequestServices.GetRequiredService<Access>().Audit(user, "price.bulk", "prices", null, $"{day:yyyy-MM-dd} items={r.Items.Count} created={c} replaced={rp}");
            return Results.Ok(new { created = c, replaced = rp });
        }).Need("bulkPricing", "manage");

        // fixed price over a date range for many rows ("V2_Bulk_Range")
        g.MapPost("/prices/bulk/range", (HttpContext http, IMongoDatabase db, ICatalog cat, RangeBulkRequest r) =>
        {
            var (user, _) = http.Ctx();
            if (!TryDate(r.From, out var f) || !TryDate(r.To, out var t) || t < f || t > Today() || (t.DayNumber - f.DayNumber) > 365) return Results.BadRequest(new { error = "bad_range" });
            if (r.OnConflict is not ("replace" or "skip")) return Results.BadRequest(new { error = "on_conflict" });
            foreach (var i in r.Items) if (Validate(i.High, i.Low, r.SourceIds, db) is { } err) return Results.BadRequest(new { error = err, i.TradeNameId });
            var active = db.GetCollection<TradeName>("tradeNames").Find(x => x.Active).ToList().Select(x => x.Id).ToHashSet();
            if (r.Items.Any(i => !active.Contains(i.TradeNameId))) return Results.BadRequest(new { error = "stopped" });
            int c = 0, rp = 0, sk = 0; var days = Days(f, t);
            foreach (var i in r.Items) { var a = Apply(db, i, days, r.SourceIds, r.OnConflict == "replace", user); c += a.Created; rp += a.Replaced; sk += a.Skipped; }
            cat.Invalidate();
            http.RequestServices.GetRequiredService<Access>().Audit(user, "price.bulk.range", "prices", null, $"{f:yyyy-MM-dd}..{t:yyyy-MM-dd} items={r.Items.Count} created={c} replaced={rp} skipped={sk}");
            return Results.Ok(new { created = c, replaced = rp, skipped = sk });
        }).Need("bulkPricing", "manage");

        // one trade name, a different price per day x city ("V2_Bulk_Days"); existing days are replaced (old values kept in the edit log)
        g.MapPost("/prices/bulk/days", (HttpContext http, IMongoDatabase db, ICatalog cat, DaysBulkRequest r) =>
        {
            var (user, _) = http.Ctx();
            if (r.Items is null || r.Items.Count == 0) return Results.BadRequest(new { error = "empty" });
            if (r.Items.Count > 2000) return Results.BadRequest(new { error = "bad_range" });
            if (db.GetCollection<TradeName>("tradeNames").Find(x => x.Id == r.TradeNameId && x.Active).FirstOrDefault() is null) return Results.BadRequest(new { error = "stopped" });
            var parsed = new List<(DayPrice P, DateOnly D)>();
            foreach (var i in r.Items)
            {
                if (!TryDate(i.Date, out var d) || d > Today()) return Results.BadRequest(new { error = "future_date" });
                if (Validate(i.High, i.Low, r.SourceIds, db) is { } err) return Results.BadRequest(new { error = err });
                parsed.Add((i, d));
            }
            int c = 0, rp = 0;
            foreach (var (p, d) in parsed) { var a = Apply(db, new PriceInput(r.TradeNameId, p.GovernorateId, p.AreaId, p.High, p.Low), [d], r.SourceIds, true, user); c += a.Created; rp += a.Replaced; }
            cat.Invalidate();
            http.RequestServices.GetRequiredService<Access>().Audit(user, "price.bulk.days", "prices", r.TradeNameId, $"items={r.Items.Count} created={c} replaced={rp}");
            return Results.Ok(new { created = c, replaced = rp });
        }).Need("bulkPricing", "manage");

        // --- stop / reactivate (products, trade names): hidden from selectors + public table, kept in history/reports ---
        foreach (var kind in new[] { "products", "tradeNames" })
        {
            g.MapPost($"/{kind}/{{id}}/stop", (HttpContext http, IMongoDatabase db, ICatalog cat, string id, StopRequest r) =>
            {
                var (user, _) = http.Ctx();
                var from = Today(); if (r.From is not null && !TryDate(r.From, out from)) return Results.BadRequest(new { error = "bad_date" });
                long n;
                if (kind == "products")
                {
                    n = db.GetCollection<Product>("products").UpdateOne(x => x.Id == id, Builders<Product>.Update.Set(x => x.Active, false).Set(x => x.StoppedFrom, from).Set(x => x.StopReason, r.Reason)).MatchedCount;
                    if (r.Cascade) db.GetCollection<TradeName>("tradeNames").UpdateMany(x => x.ProductId == id && x.Active, Builders<TradeName>.Update.Set(x => x.Active, false).Set(x => x.StoppedFrom, from).Set(x => x.StopReason, r.Reason));
                }
                else n = db.GetCollection<TradeName>("tradeNames").UpdateOne(x => x.Id == id, Builders<TradeName>.Update.Set(x => x.Active, false).Set(x => x.StoppedFrom, from).Set(x => x.StopReason, r.Reason)).MatchedCount;
                if (n == 0) return Results.NotFound();
                cat.Invalidate();
                http.RequestServices.GetRequiredService<Access>().Audit(user, "stop", kind, id, $"from={from:yyyy-MM-dd} cascade={r.Cascade} reason={r.Reason}");
                return Results.Ok();
            }).Need("stopReactivate", "manage");

            g.MapPost($"/{kind}/{{id}}/reactivate", (HttpContext http, IMongoDatabase db, ICatalog cat, string id) =>
            {
                var (user, _) = http.Ctx();
                long n = kind == "products"
                    ? db.GetCollection<Product>("products").UpdateOne(x => x.Id == id, Builders<Product>.Update.Set(x => x.Active, true).Set(x => x.StoppedFrom, null).Set(x => x.StopReason, null)).MatchedCount
                    : db.GetCollection<TradeName>("tradeNames").UpdateOne(x => x.Id == id, Builders<TradeName>.Update.Set(x => x.Active, true).Set(x => x.StoppedFrom, null).Set(x => x.StopReason, null)).MatchedCount;
                if (n == 0) return Results.NotFound();
                cat.Invalidate();
                http.RequestServices.GetRequiredService<Access>().Audit(user, "reactivate", kind, id);
                return Results.Ok();
            }).Need("stopReactivate", "manage");
        }
    }

    static Dictionary<string, TItem> ToDictionary_<TItem>(this IFindFluent<TItem, TItem> f, Func<TItem, string> key) => f.ToList().ToDictionary(key);
}
