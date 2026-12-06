using CE.Api.Data;
namespace CE.Api.Endpoints;

public static class PublicEndpoints
{
    record Row(string TradeNameId, string Company, string CompanySlug, string Product, string ProductSlug, string TradeName, string Governorate, string GovernorateSlug, decimal? Min, decimal? Max, decimal? Avg, decimal? Prev, string? UpdatedAt, bool Stale);

    public static void MapPublic(this WebApplication app)
    {
        var g = app.MapGroup("/api/public");

        g.MapGet("/prices", (ICatalog c, string? product, string? governorate, string? producer, string lang = "ar") =>
        {
            bool ar = lang != "en";
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var rows = new List<Row>();
            // Stopped (inactive) items are hidden from the current price table (ADMIN-SPEC §4).
            foreach (var tn in c.TradeNames.Where(t => t.Active))
            {
                var p = c.Products.FirstOrDefault(x => x.Id == tn.ProductId && x.Active); if (p is null) continue;
                var co = c.Producers.FirstOrDefault(x => x.Id == tn.ProducerId && x.Active); if (co is null) continue;
                if (product is not null && p.Slug != product) continue;
                if (producer is not null && co.Slug != producer) continue;
                foreach (var gv in c.Governorates.Where(x => x.Active))
                {
                    if (governorate is not null && gv.Slug != governorate) continue;
                    // city-level price only (AreaId == null) until the public area filter is designed
                    var hist = c.Prices.Where(x => x.TradeNameId == tn.Id && x.GovernorateId == gv.Id && x.AreaId == null && !x.Deleted)
                                       .OrderByDescending(x => x.Date).Take(2).ToList();
                    if (hist.Count == 0) continue;
                    var cur = hist[0]; var prev = hist.Count > 1 ? hist[1] : null;
                    rows.Add(new Row(tn.Id, ar ? co.Name.Ar : co.Name.En, co.Slug, ar ? p.Name.Ar : p.Name.En, p.Slug,
                        ar ? tn.Name.Ar : tn.Name.En, ar ? gv.Name.Ar : gv.Name.En, gv.Slug,
                        cur.Low, cur.High, (cur.Low + cur.High) / 2, prev is null ? null : (prev.Low + prev.High) / 2,
                        cur.UpdatedAt.ToString("yyyy-MM-dd HH:mm"), cur.Date < today));
                }
            }
            return Results.Ok(rows);
        });

        // Slide 1 of the hero: average per product with change vs the previous day.
        g.MapGet("/board", (ICatalog c, string lang = "ar") =>
        {
            var latest = c.Prices.Where(x => !x.Deleted && x.AreaId == null).Max(x => (DateTime?)x.UpdatedAt);
            var items = c.Products.Where(p => p.Active).Select(p =>
            {
                var tns = c.TradeNames.Where(t => t.Active && t.ProductId == p.Id).Select(t => t.Id).ToHashSet();
                var byDate = c.Prices.Where(x => !x.Deleted && x.AreaId == null && tns.Contains(x.TradeNameId))
                    .GroupBy(x => x.Date).OrderByDescending(d => d.Key).Take(2).Select(d => d.Average(x => (x.Low + x.High) / 2)).ToList();
                return new { name = lang == "en" ? p.Name.En : p.Name.Ar, slug = p.Slug,
                    avg = byDate.Count > 0 ? (decimal?)Math.Round(byDate[0]) : null,
                    change = byDate.Count > 1 ? (decimal?)Math.Round(byDate[0] - byDate[1]) : null };
            }).Where(i => i.avg is not null);
            return Results.Ok(new { updated = latest?.ToString("yyyy-MM-dd HH:mm"), items });
        });

        g.MapGet("/governorates", (ICatalog c, string lang = "ar") => c.Governorates.Where(x => x.Active).Select(x => new { x.Slug, name = lang == "en" ? x.Name.En : x.Name.Ar }));
        g.MapGet("/products", (ICatalog c, string lang = "ar") => c.Products.Where(x => x.Active).Select(x => new { x.Slug, name = lang == "en" ? x.Name.En : x.Name.Ar }));
        g.MapGet("/producers", (ICatalog c, string lang = "ar") => c.Producers.Where(x => x.Active).Select(x => new { x.Slug, x.LogoUrl, name = lang == "en" ? x.Name.En : x.Name.Ar }));
    }
}
