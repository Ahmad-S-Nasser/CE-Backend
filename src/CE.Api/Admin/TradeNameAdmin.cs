using CE.Api.Data;
using CE.Api.Domain;
using MongoDB.Driver;

namespace CE.Api.Admin;

public record TradeNameBody(string ProducerId, string ProductId, Localized Name, string? Grade, decimal? Strength);
public record PlaceRef(string GovernorateId, string? AreaId);
public record PlacesBody(List<PlaceRef> Places);

/// <summary>One-by-one management of what the map shows: each producer's trade names and where each one is sold.
/// Stop/reactivate reuse the /tradeNames/{id} endpoints; delete is only for entries that never had a price.</summary>
public static class TradeNameAdmin
{
    public static void MapAdminTradeNames(this WebApplication app)
    {
        var g = app.MapGroup("/api/admin/trade-names");

        g.MapGet("", (IMongoDatabase db, string producer) =>
        {
            var list = db.GetCollection<TradeName>("tradeNames").Find(t => t.ProducerId == producer).ToList();
            var ids = list.Select(t => t.Id).ToList();
            var places = db.GetCollection<Availability>("availability").Find(a => ids.Contains(a.TradeNameId)).ToList().ToLookup(a => a.TradeNameId);
            var priced = db.GetCollection<PriceEntry>("prices").Find(p => ids.Contains(p.TradeNameId)).Project(p => new { p.TradeNameId, p.GovernorateId, p.AreaId, p.Deleted }).ToList();
            return Results.Ok(new
            {
                items = list.Select(t => new
                {
                    id = t.Id, producerId = t.ProducerId, productId = t.ProductId, name = t.Name, grade = t.Grade, strength = t.Strength, active = t.Active,
                    places = places[t.Id].Select(a => new { governorateId = a.GovernorateId, areaId = a.AreaId }),
                    pricedPlaces = priced.Where(p => p.TradeNameId == t.Id && !p.Deleted).Select(p => new { governorateId = p.GovernorateId, areaId = p.AreaId }).Distinct(),
                    hasHistory = priced.Any(p => p.TradeNameId == t.Id),
                }),
            });
        }).Need("availability");

        g.MapPost("", (HttpContext http, IMongoDatabase db, ICatalog cat, TradeNameBody b) =>
        {
            if (Check(db, b) is { } err) return Results.BadRequest(new { error = err });
            var (u, _) = http.Ctx();
            var t = new TradeName { Id = Guid.NewGuid().ToString("N"), ProducerId = b.ProducerId, ProductId = b.ProductId, Name = Trim(b.Name), Grade = Blank(b.Grade), Strength = b.Strength };
            db.GetCollection<TradeName>("tradeNames").InsertOne(t); cat.Invalidate();
            http.RequestServices.GetRequiredService<Access>().Audit(u, "tradeNames.create", "tradeName", t.Id, t.Name.Ar);
            return Results.Ok(new { id = t.Id });
        }).Need("products", "manage");

        g.MapPut("/{id}", (HttpContext http, IMongoDatabase db, ICatalog cat, string id, TradeNameBody b) =>
        {
            var col = db.GetCollection<TradeName>("tradeNames");
            var cur = col.Find(t => t.Id == id).FirstOrDefault();
            if (cur is null) return Results.NotFound();
            if (b.ProducerId != cur.ProducerId) return Results.BadRequest(new { error = "invalid" }); // moving between companies would rewrite price history
            if (Check(db, b) is { } err) return Results.BadRequest(new { error = err });
            var (u, _) = http.Ctx();
            col.UpdateOne(t => t.Id == id, Builders<TradeName>.Update.Set(t => t.ProductId, b.ProductId).Set(t => t.Name, Trim(b.Name)).Set(t => t.Grade, Blank(b.Grade)).Set(t => t.Strength, b.Strength));
            cat.Invalidate();
            http.RequestServices.GetRequiredService<Access>().Audit(u, "tradeNames.update", "tradeName", id, b.Name.Ar);
            return Results.Ok();
        }).Need("products", "manage");

        g.MapDelete("/{id}", (HttpContext http, IMongoDatabase db, ICatalog cat, string id) =>
        {
            var col = db.GetCollection<TradeName>("tradeNames");
            var cur = col.Find(t => t.Id == id).FirstOrDefault();
            if (cur is null) return Results.NotFound();
            if (db.GetCollection<PriceEntry>("prices").Find(p => p.TradeNameId == id).Any()) return Results.BadRequest(new { error = "has_prices" }); // history must survive: stop it instead
            var (u, _) = http.Ctx();
            db.GetCollection<Availability>("availability").DeleteMany(a => a.TradeNameId == id);
            col.DeleteOne(t => t.Id == id); cat.Invalidate();
            http.RequestServices.GetRequiredService<Access>().Audit(u, "tradeNames.delete", "tradeName", id, cur.Name.Ar);
            return Results.Ok();
        }).Need("products", "delete");

        g.MapPut("/{id}/places", (HttpContext http, IMongoDatabase db, ICatalog cat, string id, PlacesBody b) =>
        {
            if (!db.GetCollection<TradeName>("tradeNames").Find(t => t.Id == id).Any()) return Results.NotFound();
            var govs = db.GetCollection<Governorate>("governorates").Find(_ => true).ToList().Select(x => x.Id).ToHashSet();
            var areas = db.GetCollection<Area>("areas").Find(_ => true).ToList().ToDictionary(x => x.Id, x => x.GovernorateId);
            var want = (b.Places ?? []).Select(p => new PlaceRef(p.GovernorateId, string.IsNullOrEmpty(p.AreaId) ? null : p.AreaId)).Distinct().ToList();
            if (want.Any(p => !govs.Contains(p.GovernorateId) || (p.AreaId is not null && areas.GetValueOrDefault(p.AreaId) != p.GovernorateId))) return Results.BadRequest(new { error = "invalid" });
            var (u, _) = http.Ctx();
            var col = db.GetCollection<Availability>("availability");
            var cur = col.Find(a => a.TradeNameId == id).ToList();
            var drop = cur.Where(a => !want.Contains(new PlaceRef(a.GovernorateId, a.AreaId))).Select(a => a.Id).ToList();
            var add = want.Where(p => !cur.Any(a => a.GovernorateId == p.GovernorateId && a.AreaId == p.AreaId)).Select(p => new Availability { Id = Guid.NewGuid().ToString("N"), TradeNameId = id, GovernorateId = p.GovernorateId, AreaId = p.AreaId }).ToList();
            if (drop.Count > 0) col.DeleteMany(a => drop.Contains(a.Id));
            if (add.Count > 0) col.InsertMany(add);
            cat.Invalidate();
            http.RequestServices.GetRequiredService<Access>().Audit(u, "availability.set", "tradeName", id, $"added={add.Count} removed={drop.Count} total={want.Count}");
            return Results.Ok(new { added = add.Count, removed = drop.Count });
        }).Need("availability", "manage");
    }

    static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    static Localized Trim(Localized n) => new(n.Ar.Trim(), n.En.Trim());
    static string? Check(IMongoDatabase db, TradeNameBody b)
    {
        if (string.IsNullOrWhiteSpace(b.Name?.Ar) || string.IsNullOrWhiteSpace(b.Name.En)) return "name_required";
        if (b.Name.Ar.Length > 120 || b.Name.En.Length > 120 || (b.Grade ?? "").Length > 20) return "too_long";
        if (b.Strength is < 10 or > 80) return "invalid";
        if (!db.GetCollection<Producer>("producers").Find(p => p.Id == b.ProducerId).Any()) return "producer_invalid";
        return db.GetCollection<Product>("products").Find(p => p.Id == b.ProductId).Any() ? null : "product_invalid";
    }
}
