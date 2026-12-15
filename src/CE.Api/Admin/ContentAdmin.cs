using System.Text.RegularExpressions;
using CE.Api.Data;
using CE.Api.Domain;
using CE.Api.Security;
using Microsoft.Extensions.FileProviders;
using MongoDB.Driver;

namespace CE.Api.Admin;

/// <summary>Admin content screens: news (+categories), ads, producers, partners, jobs, static pages, deals status, image upload.
/// Every write is permission-checked on the server and written to the audit log.</summary>
public static class ContentAdmin
{
    public static string UploadsPath(IConfiguration cfg, IWebHostEnvironment env) =>
        Path.GetFullPath(cfg["Uploads:Path"] ?? Path.Combine(env.ContentRootPath, "uploads"));

    internal static string Slugify(string s, string fallback)
    {
        var x = Regex.Replace(s.Trim().ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        return x.Length == 0 ? fallback : x[..Math.Min(x.Length, 60)];
    }
    internal static string Short() => Guid.NewGuid().ToString("N")[..6];
    static string? Need2(string? v, int max, bool required = true) => string.IsNullOrWhiteSpace(v) ? (required ? "required" : null) : v.Length > max ? "too_long" : null;
    internal static string? Both(Localized? l, int max, bool required = true) => l is null ? (required ? "required" : null) : Need2(l.Ar, max, required) ?? Need2(l.En, max, required);
    /// <summary>Images and links must be local paths (/uploads/..., /assets/...) or https URLs, never javascript: etc.</summary>
    static string? Url(string? u, bool required = false) => string.IsNullOrWhiteSpace(u) ? (required ? "required" : null)
        : (u.StartsWith('/') && !u.StartsWith("//")) || u.StartsWith("https://") ? null : "bad_url";

    internal static void Crud<T>(RouteGroupBuilder g, string route, string col, string resource, Func<T, string> getId, Action<T, string> setId,
        Func<T, string?> validate, Action<T, IMongoDatabase>? onCreate = null, Action<T, T>? onUpdate = null,
        Func<IEnumerable<T>, IEnumerable<T>>? order = null, bool create = true, bool delete = true, bool invalidate = false)
    {
        g.MapGet($"/{route}", (IMongoDatabase db) => (order ?? (x => x))(db.GetCollection<T>(col).Find(Builders<T>.Filter.Empty).ToList())).Need(resource);

        if (create)
            g.MapPost($"/{route}", (HttpContext http, IMongoDatabase db, ICatalog cat, T body) =>
            {
                var (u, _) = http.Ctx();
                if (validate(body) is { } e) return Results.BadRequest(new { error = e });
                setId(body, Guid.NewGuid().ToString("N")); onCreate?.Invoke(body, db);
                db.GetCollection<T>(col).InsertOne(body); if (invalidate) cat.Invalidate();
                http.RequestServices.GetRequiredService<Access>().Audit(u, $"{route}.create", route, getId(body));
                return Results.Ok(new { id = getId(body) });
            }).Need(resource, "manage");

        g.MapPut($"/{route}/{{id}}", (HttpContext http, IMongoDatabase db, ICatalog cat, string id, T body) =>
        {
            var (u, _) = http.Ctx();
            var c = db.GetCollection<T>(col);
            var existing = c.Find(Builders<T>.Filter.Eq("_id", id)).FirstOrDefault();
            if (existing is null) return Results.NotFound();
            if (validate(body) is { } e) return Results.BadRequest(new { error = e });
            setId(body, id); onUpdate?.Invoke(body, existing);
            c.ReplaceOne(Builders<T>.Filter.Eq("_id", id), body); if (invalidate) cat.Invalidate();
            http.RequestServices.GetRequiredService<Access>().Audit(u, $"{route}.update", route, id);
            return Results.Ok();
        }).Need(resource, "manage");

        if (delete)
            g.MapDelete($"/{route}/{{id}}", (HttpContext http, IMongoDatabase db, ICatalog cat, string id) =>
            {
                var (u, _) = http.Ctx();
                if (db.GetCollection<T>(col).DeleteOne(Builders<T>.Filter.Eq("_id", id)).DeletedCount == 0) return Results.NotFound();
                if (invalidate) cat.Invalidate();
                http.RequestServices.GetRequiredService<Access>().Audit(u, $"{route}.delete", route, id);
                return Results.Ok();
            }).Need(resource, "delete");
    }

    public static void MapAdminContent(this WebApplication app)
    {
        var g = app.MapGroup("/api/admin");

        Crud<Article>(g, "news", "articles", "news", x => x.Id, (x, i) => x.Id = i,
            x => Both(x.Title, 200) ?? Both(x.Body, 50_000, false) ?? Need2(x.CategoryId, 40) ?? Url(x.Image),
            onCreate: (x, db) => { x.Slug = $"{Slugify(x.Title.En, "news")}-{Short()}"; if (x.PublishedAt == default) x.PublishedAt = DateTime.UtcNow; x.Body = Rich.Clean(x.Body); },
            onUpdate: (x, old) => { x.Slug = old.Slug; x.Body = Rich.Clean(x.Body); }, order: l => l.OrderByDescending(a => a.PublishedAt));
        Crud<NewsCategory>(g, "newsCategories", "newsCategories", "newsCategories", x => x.Id, (x, i) => x.Id = i,
            x => Both(x.Name, 100), onCreate: (x, db) => x.Slug = $"{Slugify(x.Name.En, "cat")}-{Short()}", onUpdate: (x, old) => x.Slug = old.Slug);
        Crud<Ad>(g, "ads", "ads", "ads", x => x.Id, (x, i) => x.Id = i,
            x => (x.Placement is "home" or "news" or "partners" or "producers" ? null : "placement") ?? Url(x.Image, true) ?? Url(x.Url) ?? Need2(x.Alt, 200, false));
        foreach (var cat in new[] { "producerCategories", "partnerCategories" })
            Crud<NewsCategory>(g, cat, cat, cat, x => x.Id, (x, i) => x.Id = i, x => Both(x.Name, 100), onCreate: (x, db) => x.Slug = $"{Slugify(x.Name.En, "cat")}-{Short()}", onUpdate: (x, old) => x.Slug = old.Slug);
        Crud<Producer>(g, "producers", "producers", "producers", x => x.Id, (x, i) => x.Id = i,
            x => Both(x.Name, 120) ?? Url(x.LogoUrl) ?? Both(x.About, 40_000, false), onCreate: (x, db) => { x.Slug = $"{Slugify(x.Name.En, "producer")}-{Short()}"; x.About = Rich.Clean(x.About); }, onUpdate: (x, old) => { x.Slug = old.Slug; x.About = Rich.Clean(x.About); },
            order: l => l.OrderBy(p => p.Name.Ar), invalidate: true);
        Crud<Partner>(g, "partners", "partners", "partners", x => x.Id, (x, i) => x.Id = i,
            x => Both(x.Name, 120) ?? Url(x.Logo) ?? Url(x.Url), onCreate: (x, db) => x.Slug = $"{Slugify(x.Name.En, "partner")}-{Short()}", onUpdate: (x, old) => x.Slug = old.Slug);
        Crud<Job>(g, "jobs", "jobs", "jobs", x => x.Id, (x, i) => x.Id = i,
            x => Both(x.Title, 160) ?? Both(x.Description, 40_000, false) ?? Need2(x.Location, 120, false),
            onCreate: (x, db) => { x.Slug = $"{Slugify(x.Title.En, "job")}-{Short()}"; x.PostedAt = DateTime.UtcNow; x.Description = Rich.Clean(x.Description); }, onUpdate: (x, old) => { x.Slug = old.Slug; x.PostedAt = old.PostedAt; x.Description = Rich.Clean(x.Description); },
            order: l => l.OrderByDescending(j => j.PostedAt));
        // static pages: edit only (about / vision / disclaimer exist from the seed)
        Crud<SitePage>(g, "pages", "pages", "pages", x => x.Id, (x, i) => x.Id = i,
            x => Both(x.Title, 160) ?? Both(x.Body, 100_000, false), onUpdate: (x, old) => { x.Slug = old.Slug; x.Body = Rich.Clean(x.Body); }, create: false, delete: false);

        g.MapPut("/deals/{id}/status", (HttpContext http, IMongoDatabase db, string id, StatusBody b) =>
        {
            var (u, _) = http.Ctx();
            if (b.Status is not ("new" or "contacted" or "won" or "lost")) return Results.BadRequest(new { error = "invalid" });
            if (db.GetCollection<QuoteRequest>("quoteRequests").UpdateOne(x => x.Id == id, Builders<QuoteRequest>.Update.Set(x => x.Status, b.Status)).MatchedCount == 0) return Results.NotFound();
            http.RequestServices.GetRequiredService<Access>().Audit(u, "deal.status", "deal", id, b.Status);
            return Results.Ok();
        }).Need("deals", "manage");

        // --- image upload: jpg/png/webp only (no SVG), magic-byte checked, random name, 5 MB ---
        g.MapPost("/upload", async (HttpContext http, IConfiguration cfg, IWebHostEnvironment env, IFormFile file) =>
        {
            var (u, role) = http.Ctx();
            if (file.Length is 0 or > 5 * 1024 * 1024) return Results.BadRequest(new { error = "file_size" });
            var head = new byte[12];
            await using (var s = file.OpenReadStream()) { var n = await s.ReadAsync(head); if (n < 12) return Results.BadRequest(new { error = "file_type" }); }
            string? ext = head is [0xFF, 0xD8, 0xFF, ..] ? ".jpg"
                : head is [0x89, 0x50, 0x4E, 0x47, ..] ? ".png"
                : head is [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50] ? ".webp" : null;
            if (ext is null) return Results.BadRequest(new { error = "file_type" });
            var dir = UploadsPath(cfg, env); Directory.CreateDirectory(dir);
            var name = Guid.NewGuid().ToString("N") + ext;
            await using (var fs = File.Create(Path.Combine(dir, name))) await file.CopyToAsync(fs);
            http.RequestServices.GetRequiredService<Access>().Audit(u, "upload", "file", name, $"{file.Length} bytes");
            return Results.Ok(new { url = $"/uploads/{name}" });
        }).RequireAuthorization().AddEndpointFilter(async (ctx, next) =>
        {
            // any role that can manage a content type with images may upload
            var r = ctx.HttpContext.RequestServices.GetRequiredService<Access>().Resolve(ctx.HttpContext.User);
            if (r is null) return Results.Unauthorized();
            if (!new[] { "news", "ads", "producers", "partners", "slides" }.Any(k => Access.Allows(r.Value.Role, k, "manage"))) return Results.Json(new { error = "forbidden" }, statusCode: 403);
            ctx.HttpContext.Items[AdminGuard.Key] = r.Value;
            return await next(ctx);
        }).DisableAntiforgery();
    }

    /// <summary>Serves /uploads with nosniff so uploaded files can never be interpreted as anything but images.</summary>
    public static void UseUploads(this WebApplication app)
    {
        var dir = UploadsPath(app.Configuration, app.Environment); Directory.CreateDirectory(dir);
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(dir), RequestPath = "/uploads", ServeUnknownFileTypes = false,
            OnPrepareResponse = c => { c.Context.Response.Headers["X-Content-Type-Options"] = "nosniff"; c.Context.Response.Headers["Cache-Control"] = "public, max-age=86400"; },
        });
    }
}
public record StatusBody(string Status);
