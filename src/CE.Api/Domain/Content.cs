using CE.Api.Domain;
namespace CE.Api.Domain;

public class Slide
{
    public string Id { get; set; } = "";
    public int Order { get; set; }
    public bool Active { get; set; } = true;
    /// <summary>Slide 1 (Order 0, Kind "board") always renders the live price board; its text is still editable.</summary>
    public string Kind { get; set; } = "facts";
    public string Image { get; set; } = "";
    public Localized Eyebrow { get; set; } = new("", "");
    public Localized Title { get; set; } = new("", "");
    public Localized Text { get; set; } = new("", "");
    public Localized Cta { get; set; } = new("", "");
    public string Href { get; set; } = "";
    public List<Fact> Facts { get; set; } = [];
}
public record Fact(Localized Value, Localized Label);

public class NewsCategory { public string Id { get; set; } = ""; public string Slug { get; set; } = ""; public Localized Name { get; set; } = new("", ""); }
public class Article
{
    public string Id { get; set; } = ""; public string Slug { get; set; } = ""; public string CategoryId { get; set; } = "";
    public Localized Title { get; set; } = new("", ""); public Localized Body { get; set; } = new("", "");
    public string? Image { get; set; } public DateTime PublishedAt { get; set; } public bool Published { get; set; } = true;
}
public class Partner { public string Id { get; set; } = ""; public string Slug { get; set; } = ""; public string Category { get; set; } = "partners"; public Localized Name { get; set; } = new("", ""); public string? Logo { get; set; } public string? Url { get; set; } public bool Visible { get; set; } = true; }
/// <summary>Paid placements. Always labelled "Sponsored" on the site; never inside price tables.</summary>
public class Ad { public string Id { get; set; } = ""; public string Placement { get; set; } = "home"; public string Image { get; set; } = ""; public string? Url { get; set; } public string Alt { get; set; } = ""; public bool Active { get; set; } = true; }
public class Job { public string Id { get; set; } = ""; public string Slug { get; set; } = ""; public Localized Title { get; set; } = new("", ""); public Localized Description { get; set; } = new("", ""); public string Location { get; set; } = ""; public bool Active { get; set; } = true; public DateTime PostedAt { get; set; } }
public class JobApplication { public string Id { get; set; } = ""; public string JobId { get; set; } = ""; public string Name { get; set; } = ""; public string Email { get; set; } = ""; public string Phone { get; set; } = ""; public string Message { get; set; } = ""; public DateTime CreatedAt { get; set; } }
public class QuoteRequest { public string Id { get; set; } = ""; public string Name { get; set; } = ""; public string Company { get; set; } = ""; public string Phone { get; set; } = ""; public string Email { get; set; } = ""; public string Product { get; set; } = ""; public string Governorate { get; set; } = ""; public string Quantity { get; set; } = ""; public string Notes { get; set; } = ""; public DateTime CreatedAt { get; set; } public string Status { get; set; } = "new"; }
/// <summary>Editable static page (about, vision, disclaimer). Admin edits, reviewer approves.</summary>
public class SitePage { public string Id { get; set; } = ""; public string Slug { get; set; } = ""; public Localized Title { get; set; } = new("", ""); public Localized Body { get; set; } = new("", ""); public bool Published { get; set; } = true; }
/// <summary>Subscription plan. Payment is offline; price/duration set by admin. Price null = "to be set".</summary>
public class Plan { public string Id { get; set; } = ""; public int Order { get; set; } public Localized Name { get; set; } = new("", ""); public int Days { get; set; } public decimal? Price { get; set; } public bool Active { get; set; } = true; }
public class NewsletterSignup { public string Id { get; set; } = ""; public string Name { get; set; } = ""; public string Email { get; set; } = ""; public List<string> Topics { get; set; } = []; public DateTime CreatedAt { get; set; } }
