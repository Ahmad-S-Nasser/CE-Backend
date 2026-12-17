using CE.Api.Data;
using CE.Api.Domain;
using MongoDB.Driver;

namespace CE.Api.Admin;

public record AvailabilityBody(string GovernorateId, string? AreaId, List<string> TradeNameIds);

/// <summary>Where each trade name is sold (feeds the manufacturers map). Edited per place: a governorate (all of it) or one administrative area.
/// A name that already has a price row in the place shows on the map regardless, so it is reported as "priced" and cannot be unlinked here.</summary>
public static class AvailabilityAdmin
{
    public static void MapAdminAvailability(this WebApplication app)
    {
        var g = app.MapGroup("/api/admin/availability");

        g.MapGet("/lookups", (IMongoDatabase db) => new
        {
            governorates = db.GetCollection<Governorate>("governorates").Find(_ => true).ToList().Select(x => new { id = x.Id, name = x.Name }),
            areas = db.GetCollection<Area>("areas").Find(_ => true).ToList().Select(x => new { id = x.Id, governorateId = x.GovernorateId, name = x.Name, active = x.Active }),
            producers = db.GetCollection<Producer>("producers").Find(_ => true).ToList().Select(x => new { id = x.Id, name = x.Name, logoUrl = x.LogoUrl }),
            products = db.GetCollection<Product>("products").Find(_ => true).ToList().Select(x => new { id = x.Id, name = x.Name }),
        }).Need("availability");

        g.MapGet("", (IMongoDatabase db, string governorate, string? area) =>
        {
            var gv = db.GetCollection<Governorate>("governorates").Find(x => x.Id == governorate).FirstOrDefault();
            if (gv is null) return Results.NotFound();
            var areaId = string.IsNullOrEmpty(area) ? null : area;
            if (areaId is not null && db.GetCollection<Area>("areas").Find(a => a.Id == areaId && a.GovernorateId == governorate).FirstOrDefault() is null) return Results.NotFound();
            var linked = db.GetCollection<Availability>("availability").Find(a => a.GovernorateId == governorate && a.AreaId == areaId).ToList().Select(a => a.TradeNameId).ToHashSet();
            var priced = db.GetCollection<PriceEntry>("prices").Distinct(p => p.TradeNameId, p => p.GovernorateId == governorate && p.AreaId == areaId && !p.Deleted).ToList().ToHashSet();
            var items = db.GetCollection<TradeName>("tradeNames").Find(_ => true).ToList()
                .Select(t => new { id = t.Id, productId = t.ProductId, producerId = t.ProducerId, name = t.Name, grade = t.Grade, strength = t.Strength, active = t.Active, linked = linked.Contains(t.Id), priced = priced.Contains(t.Id) });
            return Results.Ok(new { items });
        }).Need("availability");

        g.MapPut("", (HttpContext http, IMongoDatabase db, ICatalog cat, AvailabilityBody b) =>
        {
            var (user, _) = http.Ctx();
            var areaId = string.IsNullOrEmpty(b.AreaId) ? null : b.AreaId;
            if (db.GetCollection<Governorate>("governorates").Find(x => x.Id == b.GovernorateId).FirstOrDefault() is null) return Results.BadRequest(new { error = "invalid" });
            if (areaId is not null && db.GetCollection<Area>("areas").Find(a => a.Id == areaId && a.GovernorateId == b.GovernorateId).FirstOrDefault() is null) return Results.BadRequest(new { error = "invalid" });
            var known = db.GetCollection<TradeName>("tradeNames").Find(_ => true).Project(t => t.Id).ToList().ToHashSet();
            var want = (b.TradeNameIds ?? []).Distinct().ToList();
            if (want.Any(x => !known.Contains(x))) return Results.BadRequest(new { error = "invalid" });

            var col = db.GetCollection<Availability>("availability");
            var cur = col.Find(a => a.GovernorateId == b.GovernorateId && a.AreaId == areaId).ToList();
            var drop = cur.Where(a => !want.Contains(a.TradeNameId)).Select(a => a.Id).ToList();
            var add = want.Where(w => cur.All(a => a.TradeNameId != w)).Select(w => new Availability { Id = Guid.NewGuid().ToString("N"), TradeNameId = w, GovernorateId = b.GovernorateId, AreaId = areaId }).ToList();
            if (drop.Count > 0) col.DeleteMany(a => drop.Contains(a.Id));
            if (add.Count > 0) col.InsertMany(add);
            cat.Invalidate();
            http.RequestServices.GetRequiredService<Access>().Audit(user, "availability.set", "governorate", b.GovernorateId, $"area={areaId ?? "-"} added={add.Count} removed={drop.Count} total={want.Count}");
            return Results.Ok(new { added = add.Count, removed = drop.Count });
        }).Need("availability", "manage");
    }
}
