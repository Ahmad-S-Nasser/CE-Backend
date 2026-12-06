using CE.Api.Domain;
namespace CE.Api.Data;

/// <summary>Read side used by the public site. Implemented by Mongo and by an in-memory seed for dev.</summary>
public interface ICatalog
{
    IReadOnlyList<Product> Products { get; }
    IReadOnlyList<Producer> Producers { get; }
    IReadOnlyList<Governorate> Governorates { get; }
    IReadOnlyList<TradeName> TradeNames { get; }
    /// <summary>Latest two price dates per row are derived from this; history is never filtered by Active.</summary>
    IReadOnlyList<PriceEntry> Prices { get; }
}

public class InMemoryCatalog : ICatalog
{
    public IReadOnlyList<Product> Products { get; }
    public IReadOnlyList<Producer> Producers { get; }
    public IReadOnlyList<Governorate> Governorates { get; }
    public IReadOnlyList<TradeName> TradeNames { get; }
    public IReadOnlyList<PriceEntry> Prices { get; }

    public InMemoryCatalog()
    {
        Products = new[]
        {
            new Product{Id="p-ord",CategoryId="cement",Slug="ordinary",Name=new("أسمنت بورتلاندى عادي","Ordinary Portland cement")},
            new Product{Id="p-poz",CategoryId="cement",Slug="pozzolanic",Name=new("أسمنت بورتلاندى بوزلانى","Portland pozzolanic cement")},
            new Product{Id="p-res",CategoryId="cement",Slug="resistant",Name=new("أسمنت بورتلاندى مقاوم","Sulfate-resistant cement")},
            new Product{Id="p-mix",CategoryId="cement",Slug="blended",Name=new("أسمنت مخلوط","Blended cement")},
        };
        Producers = new[]
        {
            new Producer{Id="c-sv",Slug="south-valley",Name=new("جنوب الوادى","South Valley Cement")},
            new Producer{Id="c-nat",Slug="national-beni-suef",Name=new("الوطنية للأسمنت ببني سويف","National Cement")},
            new Producer{Id="c-arab",Slug="arabian",Name=new("الشركة العربية للأسمنت","Arabian Cement")},
            new Producer{Id="c-nile",Slug="wadi-el-nile",Name=new("أسمنت وادي النيل","Wadi El Nile Cement")},
        };
        Governorates = new[]
        {
            new Governorate{Id="g-cai",Slug="cairo",Name=new("القاهرة","Cairo")},
            new Governorate{Id="g-gza",Slug="giza",Name=new("الجيزة","Giza")},
            new Governorate{Id="g-alx",Slug="alexandria",Name=new("الإسكندرية","Alexandria")},
        };
        TradeNames = new[]
        {
            new TradeName{Id="t1",ProductId="p-ord",ProducerId="c-sv",Name=new("جنوب الوادى 42.5","South Valley 42.5")},
            new TradeName{Id="t2",ProductId="p-ord",ProducerId="c-nile",Name=new("وادي النيل 42.5","Wadi El Nile 42.5")},
            new TradeName{Id="t3",ProductId="p-poz",ProducerId="c-arab",Name=new("المسلح بلس 42.5","Al-Mosalah Plus 42.5")},
            new TradeName{Id="t4",ProductId="p-ord",ProducerId="c-nat",Name=new("السهم 42.5","Al-Sahm 42.5")},
        };
        // Dev seed from design sample (observed 2026-11-20). Replaced by real data from the admin / import.
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var rows = new (string t, string g, decimal lo, decimal hi, decimal prevMid)[]
        {
            ("t1","g-cai",3850,3870,3860), ("t2","g-cai",3780,3780,3780),
            ("t3","g-cai",3970,3980,3960), ("t4","g-cai",3850,3860,3870),
            ("t1","g-gza",3840,3860,3850), ("t1","g-alx",3880,3900,3890),
        };
        var list = new List<PriceEntry>();
        foreach (var r in rows)
        {
            var stamp = DateTime.UtcNow.Date.AddHours(9).AddMinutes(30);
            list.Add(new PriceEntry{Id=Guid.NewGuid().ToString("N"),TradeNameId=r.t,GovernorateId=r.g,Date=today.AddDays(-1),Low=r.prevMid,High=r.prevMid,UpdatedAt=stamp.AddDays(-1)});
            list.Add(new PriceEntry{Id=Guid.NewGuid().ToString("N"),TradeNameId=r.t,GovernorateId=r.g,Date=today,Low=r.lo,High=r.hi,UpdatedAt=stamp});
        }
        Prices = list;
    }
}
