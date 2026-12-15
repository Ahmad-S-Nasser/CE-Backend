using CE.Api.Data;
using CE.Api.Domain;
using MongoDB.Driver;
namespace CE.Api.Endpoints;

public static class ContentEndpoints
{
    static string L(Localized l, string lang) => lang == "en" && !string.IsNullOrWhiteSpace(l.En) ? l.En : l.Ar;
    static bool Ok(string? s, int max, bool required = true) => string.IsNullOrWhiteSpace(s) ? !required : s.Length <= max;

    public static void MapContent(this WebApplication app)
    {
        var g = app.MapGroup("/api/public");

        g.MapGet("/slides", (IMongoDatabase db, string lang = "ar") =>
            db.GetCollection<Slide>("slides").Find(s => s.Active).SortBy(s => s.Order).ToList().Select(s => new
            {
                s.Id, s.Kind, s.Image, s.Href, eyebrow = L(s.Eyebrow, lang), title = L(s.Title, lang), text = L(s.Text, lang), cta = L(s.Cta, lang),
                facts = s.Facts.Select(f => new { value = L(f.Value, lang), label = L(f.Label, lang) })
            }));

        // Sponsored placements: separate endpoint, the site always renders the "Sponsored" label.
        g.MapGet("/ads", (IMongoDatabase db, string placement = "home") =>
            db.GetCollection<Ad>("ads").Find(a => a.Active && a.Placement == placement).ToList().Select(a => new { a.Id, a.Image, a.Url, a.Alt }));

        g.MapGet("/news/categories", (IMongoDatabase db, string lang = "ar") =>
            db.GetCollection<NewsCategory>("newsCategories").Find(_ => true).ToList().Select(c => new { c.Slug, name = L(c.Name, lang) }));

        g.MapGet("/news", (IMongoDatabase db, string? category, string lang = "ar", int take = 20) =>
        {
            var cats = db.GetCollection<NewsCategory>("newsCategories").Find(_ => true).ToList();
            var f = Builders<Article>.Filter.Eq(a => a.Published, true) & Builders<Article>.Filter.Lte(a => a.PublishedAt, DateTime.UtcNow);
            if (category is not null) { var c = cats.FirstOrDefault(x => x.Slug == category); if (c is null) return Results.Ok(Array.Empty<object>()); f &= Builders<Article>.Filter.Eq(a => a.CategoryId, c.Id); }
            var list = db.GetCollection<Article>("articles").Find(f).SortByDescending(a => a.PublishedAt).Limit(Math.Clamp(take, 1, 50)).ToList();
            return Results.Ok(list.Select(a => new { a.Slug, a.Image, a.PublishedAt, title = L(a.Title, lang), category = L(cats.FirstOrDefault(c => c.Id == a.CategoryId)?.Name ?? new("", ""), lang), categorySlug = cats.FirstOrDefault(c => c.Id == a.CategoryId)?.Slug }));
        });

        g.MapGet("/news/{slug}", (IMongoDatabase db, string slug, string lang = "ar") =>
        {
            var a = db.GetCollection<Article>("articles").Find(x => x.Slug == slug && x.Published && x.PublishedAt <= DateTime.UtcNow).FirstOrDefault();
            if (a is null) return Results.NotFound();
            var c = db.GetCollection<NewsCategory>("newsCategories").Find(x => x.Id == a.CategoryId).FirstOrDefault();
            return Results.Ok(new { a.Slug, a.Image, a.PublishedAt, title = L(a.Title, lang), body = L(a.Body, lang), category = c is null ? "" : L(c.Name, lang) });
        });

        g.MapGet("/pages/{slug}", (IMongoDatabase db, string slug, string lang = "ar") =>
        {
            var p = db.GetCollection<SitePage>("pages").Find(x => x.Slug == slug && x.Published).FirstOrDefault();
            return p is null ? Results.NotFound() : Results.Ok(new { p.Slug, title = L(p.Title, lang), body = L(p.Body, lang) });
        });
        g.MapGet("/plans", (IMongoDatabase db, string lang = "ar") =>
            db.GetCollection<Plan>("plans").Find(p => p.Active).SortBy(p => p.Order).ToList().Select(p => new { p.Id, p.Days, p.Price, name = L(p.Name, lang) }));

        g.MapGet("/partners"
, (IMongoDatabase db, string lang = "ar") =>
            db.GetCollection<Partner>("partners").Find(p => p.Visible).ToList().Select(p => new { p.Slug, p.Logo, p.Url, name = L(p.Name, lang) }));

        g.MapGet("/jobs", (IMongoDatabase db, string lang = "ar") =>
            db.GetCollection<Job>("jobs").Find(j => j.Active).SortByDescending(j => j.PostedAt).ToList().Select(j => new { j.Slug, j.Location, j.PostedAt, title = L(j.Title, lang), description = L(j.Description, lang) }));

        g.MapGet("/producers/{slug}", (ICatalog c, IMongoDatabase db, string slug, string lang = "ar") =>
        {
            var p = c.Producers.FirstOrDefault(x => x.Slug == slug && x.Active);
            if (p is null) return Results.NotFound();
            var tns = c.TradeNames.Where(t => t.ProducerId == p.Id && t.Active).ToList();
            var ids = tns.Select(t => t.Id).ToList();
            var where = db.GetCollection<Availability>("availability").Find(a => ids.Contains(a.TradeNameId)).ToList().Select(a => a.GovernorateId).ToHashSet();
            return Results.Ok(new
            {
                p.Slug, p.LogoUrl, name = L(p.Name, lang), about = L(p.About, lang),
                products = tns.Select(t => new { id = t.Id, name = L(t.Name, lang), product = L(c.Products.FirstOrDefault(x => x.Id == t.ProductId)?.Name ?? new Localized("", ""), lang), t.Grade, t.Strength }),
                governorates = c.Governorates.Where(g => g.Active && where.Contains(g.Id)).Select(g => new { g.Slug, name = L(g.Name, lang) }),
            });
        });
        g.MapGet("/products/{slug}", (ICatalog c, string slug, string lang = "ar") =>
        {
            var p = c.Products.FirstOrDefault(x => x.Slug == slug && x.Active);
            return p is null ? Results.NotFound() : Results.Ok(new { p.Slug, name = L(p.Name, lang) });
        });

        // --- public forms (rate limited; stored for the admin Deals / Applications screens) ---
        g.MapPost("/quote", (IMongoDatabase db, QuoteRequest q) =>
        {
            if (!Ok(q.Name, 120) || !Ok(q.Phone, 30) || !Ok(q.Email, 160, false) || !Ok(q.Company, 160, false) || !Ok(q.Product, 120, false) || !Ok(q.Governorate, 80, false) || !Ok(q.Quantity, 60, false) || !Ok(q.Notes, 2000, false))
                return Results.BadRequest(new { error = "invalid" });
            q.Id = Guid.NewGuid().ToString("N"); q.CreatedAt = DateTime.UtcNow; q.Status = "new";
            db.GetCollection<QuoteRequest>("quoteRequests").InsertOne(q);
            return Results.Ok(new { ok = true });
        }).RequireRateLimiting("forms");

        g.MapPost("/newsletter", (IMongoDatabase db, NewsletterSignup s) =>
        {
            var email = s.Email?.Trim().ToLowerInvariant() ?? "";
            if (!email.Contains('@') || !Ok(email, 160) || !Ok(s.Name, 120, false) || s.Topics is null || s.Topics.Count > 5 || s.Topics.Any(t => !Ok(t, 40))) return Results.BadRequest(new { error = "invalid" });
            var col = db.GetCollection<NewsletterSignup>("newsletter");
            if (col.CountDocuments(x => x.Email == email) == 0) // idempotent: a repeat signup is not an error and reveals nothing
                col.InsertOne(new NewsletterSignup { Id = Guid.NewGuid().ToString("N"), Name = s.Name?.Trim() ?? "", Email = email, Topics = s.Topics, CreatedAt = DateTime.UtcNow });
            return Results.Ok(new { ok = true });
        }).RequireRateLimiting("forms");

        g.MapPost("/jobs/{slug}/apply", (IMongoDatabase db, string slug, JobApplication a) =>
        {
            var job = db.GetCollection<Job>("jobs").Find(j => j.Slug == slug && j.Active).FirstOrDefault();
            if (job is null) return Results.NotFound();
            if (!Ok(a.Name, 120) || !Ok(a.Email, 160) || !Ok(a.Phone, 30) || !Ok(a.Message, 3000, false)) return Results.BadRequest(new { error = "invalid" });
            a.Id = Guid.NewGuid().ToString("N"); a.JobId = job.Id; a.CreatedAt = DateTime.UtcNow;
            db.GetCollection<JobApplication>("jobApplications").InsertOne(a);
            return Results.Ok(new { ok = true });
        }).RequireRateLimiting("forms");
    }
}
