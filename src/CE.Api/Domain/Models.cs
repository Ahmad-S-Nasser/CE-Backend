namespace CE.Api.Domain;

public record Localized(string Ar, string En);

/// <summary>category → product → producer → governorate. Category lets us add steel/gypsum later.</summary>
public class Category { public string Id { get; set; } = ""; public Localized Name { get; set; } = new("", ""); public string Slug { get; set; } = ""; public bool Active { get; set; } = true; }

/// <summary>A product type, e.g. "أسمنت بورتلاندى عادي". Stopped = Active false (hidden from selectors and the public table, kept in history).</summary>
public class Product { public string Id { get; set; } = ""; public string CategoryId { get; set; } = ""; public Localized Name { get; set; } = new("", ""); public string Slug { get; set; } = ""; public bool Active { get; set; } = true; public DateOnly? StoppedFrom { get; set; } public string? StopReason { get; set; } }

public class Producer { public string Id { get; set; } = ""; public Localized Name { get; set; } = new("", ""); public string Slug { get; set; } = ""; public string? LogoUrl { get; set; } public string? CategoryId { get; set; } public Localized About { get; set; } = new("", ""); public bool Active { get; set; } = true; }

public class Governorate { public string Id { get; set; } = ""; public Localized Name { get; set; } = new("", ""); public string Slug { get; set; } = ""; public string? Iso { get; set; } public bool Active { get; set; } = true; }

/// <summary>Optional administrative area inside a governorate (ADMIN-SPEC §3).</summary>
public class Area { public string Id { get; set; } = ""; public string GovernorateId { get; set; } = ""; public Localized Name { get; set; } = new("", ""); public bool Active { get; set; } = true; }

/// <summary>Trade name ("الأسماء التجارية", shown in admin as "الأسعار"): a producer's brand of a product.</summary>
public class TradeName { public string Id { get; set; } = ""; public string ProductId { get; set; } = ""; public string ProducerId { get; set; } = ""; public Localized Name { get; set; } = new("", ""); public string? Grade { get; set; } public decimal? Strength { get; set; } public bool Active { get; set; } = true; public DateOnly? StoppedFrom { get; set; } public string? StopReason { get; set; } }

public class Source { public string Id { get; set; } = ""; public Localized Name { get; set; } = new("", ""); public bool Active { get; set; } = true; }

public class PriceEdit { public decimal High { get; set; } public decimal Low { get; set; } public DateTime At { get; set; } public string? By { get; set; } }

/// <summary>One price per (tradeName, governorate, area-or-null, date).</summary>
public class PriceEntry
{
    public string Id { get; set; } = "";
    public string TradeNameId { get; set; } = "";
    public string GovernorateId { get; set; } = "";
    public string? AreaId { get; set; }
    public DateOnly Date { get; set; }
    public decimal High { get; set; }
    public decimal Low { get; set; }
    public DateTime UpdatedAt { get; set; }
    public bool Deleted { get; set; }
    public List<string> SourceIds { get; set; } = [];
    public string? UpdatedBy { get; set; }
    /// <summary>Old values kept when a day is replaced ("old value kept in the edit log").</summary>
    public List<PriceEdit> Edits { get; set; } = [];
}

/// <summary>Where a trade name is sold: governorate (and optionally an administrative area). Independent of prices, so the map works before any price is entered; a price for a new place adds its row automatically.</summary>
public class Availability { public string Id { get; set; } = ""; public string TradeNameId { get; set; } = ""; public string GovernorateId { get; set; } = ""; public string? AreaId { get; set; } }
