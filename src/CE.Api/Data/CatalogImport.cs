using System.Text.Json;
using CE.Api.Admin;
using CE.Api.Domain;
using MongoDB.Driver;

namespace CE.Api.Data;

/// <summary>One-off command: <c>dotnet run -- import-catalog [path-to-catalog-dir] [--replace]</c>.
/// Loads data/catalog/catalog.json (built from the companies-and-products workbook by tools/catalog) and its logos.
/// Without --replace it only reports what it would do. With --replace it DELETES the current categories, products, producers, trade names,
/// governorates, areas, prices, availability and alerts and inserts the catalog instead.</summary>
public static class CatalogImport
{
    record Name(string Ar, string En);
    record CCat(string Id, string Slug, string Ar, string En);
    record CProd(string Id, string Slug, string Ar, string En);
    record CGov(string Id, string Slug, string Iso, string Ar, string En);
    record CArea(string Id, string GovernorateId, string Ar, string En);
    record CProducer(string Id, string Slug, string Ar, string En, string? Logo);
    record CTrade(string Id, string ProducerId, string ProductId, string Ar, string En, string? Grade, decimal? Strength);
    record CAvail(string TradeNameId, string GovernorateId, string? AreaId);
    record Catalog(List<CCat> Categories, List<CProd> Products, List<CGov> Governorates, List<CArea> Areas, List<CProducer> Producers, List<CTrade> TradeNames, List<CAvail> Availability);

    public static int Run(IMongoDatabase db, IConfiguration cfg, IWebHostEnvironment env, string[] args)
    {
        var replace = args.Contains("--replace");
        var dir = args.Skip(1).FirstOrDefault(a => !a.StartsWith("--")) ?? Path.Combine(FindRepoRoot(env.ContentRootPath), "data", "catalog");
        var file = Path.Combine(dir, "catalog.json");
        if (!File.Exists(file)) { Console.Error.WriteLine($"catalog.json not found in {dir}"); return 1; }
        var cat = JsonSerializer.Deserialize<Catalog>(File.ReadAllText(file), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

        Console.WriteLine($"catalog: {cat.Products.Count} products, {cat.Governorates.Count} governorates, {cat.Areas.Count} areas, {cat.Producers.Count} producers, {cat.TradeNames.Count} trade names, {cat.Availability.Count} availability rows");
        var existing = new[] { "products", "producers", "tradeNames", "governorates", "areas", "prices", "availability", "alerts" }.Select(n => $"{n}={db.GetCollection<MongoDB.Bson.BsonDocument>(n).CountDocuments(_ => true)}");
        Console.WriteLine("current data: " + string.Join(", ", existing));
        if (!replace) { Console.WriteLine("Nothing changed. Add --replace to delete the data above and import the catalog."); return 0; }

        // logos are copied next to admin uploads and served from /uploads
        var up = ContentAdmin.UploadsPath(cfg, env); Directory.CreateDirectory(up);
        string? Logo(CProducer p)
        {
            if (string.IsNullOrEmpty(p.Logo)) return null;
            if (p.Logo.StartsWith('/')) return p.Logo; // an existing site asset
            var src = Path.Combine(dir, "logos", p.Logo); if (!File.Exists(src)) { Console.WriteLine($"  missing logo {p.Logo}"); return null; }
            var name = $"logo-{p.Id}.png"; File.Copy(src, Path.Combine(up, name), true); return $"/uploads/{name}";
        }

        foreach (var n in new[] { "categories", "products", "producers", "tradeNames", "governorates", "areas", "prices", "availability", "alerts" }) db.DropCollection(n);
        Localized L(string a, string e) => new(a, e);
        db.GetCollection<Category>("categories").InsertMany(cat.Categories.Select(c => new Category { Id = c.Id, Slug = c.Slug, Name = L(c.Ar, c.En) }));
        db.GetCollection<Product>("products").InsertMany(cat.Products.Select(p => new Product { Id = p.Id, CategoryId = "cement", Slug = p.Slug, Name = L(p.Ar, p.En) }));
        db.GetCollection<Governorate>("governorates").InsertMany(cat.Governorates.Select(g => new Governorate { Id = g.Id, Slug = g.Slug, Iso = g.Iso, Name = L(g.Ar, g.En) }));
        db.GetCollection<Area>("areas").InsertMany(cat.Areas.Select(a => new Area { Id = a.Id, GovernorateId = a.GovernorateId, Name = L(a.Ar, a.En) }));
        db.GetCollection<Producer>("producers").InsertMany(cat.Producers.Select(p => new Producer { Id = p.Id, Slug = p.Slug, Name = L(p.Ar, p.En), LogoUrl = Logo(p) }));
        db.GetCollection<TradeName>("tradeNames").InsertMany(cat.TradeNames.Select(t => new TradeName { Id = t.Id, ProducerId = t.ProducerId, ProductId = t.ProductId, Name = L(t.Ar, t.En), Grade = string.IsNullOrEmpty(t.Grade) ? null : t.Grade, Strength = t.Strength }));
        db.GetCollection<Availability>("availability").InsertMany(cat.Availability.Select(a => new Availability { Id = Guid.NewGuid().ToString("N"), TradeNameId = a.TradeNameId, GovernorateId = a.GovernorateId, AreaId = a.AreaId }));
        Console.WriteLine("Imported. Prices were removed: enter them in the admin (Prices / bulk pricing).");
        return 0;
    }

    static string FindRepoRoot(string from)
    {
        for (var d = new DirectoryInfo(from); d is not null; d = d.Parent) if (Directory.Exists(Path.Combine(d.FullName, "data", "catalog"))) return d.FullName;
        return from;
    }
}
