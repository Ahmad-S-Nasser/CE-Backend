using CE.Api.Domain;
using MongoDB.Driver;
namespace CE.Api.Data;

/// <summary>Read snapshot for the public site, cached 30s. Admin writes call Invalidate().</summary>
public interface ICatalog
{
    IReadOnlyList<Product> Products { get; }
    IReadOnlyList<Producer> Producers { get; }
    IReadOnlyList<Governorate> Governorates { get; }
    IReadOnlyList<TradeName> TradeNames { get; }
    IReadOnlyList<PriceEntry> Prices { get; }
    void Invalidate();
}

public class MongoCatalog(IMongoDatabase db) : ICatalog
{
    record Snap(List<Product> P, List<Producer> Pr, List<Governorate> G, List<TradeName> T, List<PriceEntry> Pe, DateTime At);
    Snap? _s;
    readonly object _lock = new();

    Snap S()
    {
        var s = _s;
        if (s is not null && (DateTime.UtcNow - s.At).TotalSeconds < 30) return s;
        lock (_lock)
        {
            // History/reports must not filter on Active, so everything is loaded; public endpoints filter.
            return _s = new Snap(
                db.GetCollection<Product>("products").Find(_ => true).ToList(),
                db.GetCollection<Producer>("producers").Find(_ => true).ToList(),
                db.GetCollection<Governorate>("governorates").Find(_ => true).ToList(),
                db.GetCollection<TradeName>("tradeNames").Find(_ => true).ToList(),
                db.GetCollection<PriceEntry>("prices").Find(x => !x.Deleted).ToList(),
                DateTime.UtcNow);
        }
    }
    public IReadOnlyList<Product> Products => S().P;
    public IReadOnlyList<Producer> Producers => S().Pr;
    public IReadOnlyList<Governorate> Governorates => S().G;
    public IReadOnlyList<TradeName> TradeNames => S().T;
    public IReadOnlyList<PriceEntry> Prices => S().Pe;
    public void Invalidate() => _s = null;
}
