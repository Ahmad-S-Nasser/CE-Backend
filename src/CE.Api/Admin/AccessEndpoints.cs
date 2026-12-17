using System.Threading.RateLimiting;
using CE.Api.Data;
using CE.Api.Domain;
using CE.Api.Security;
using MongoDB.Driver;

namespace CE.Api.Admin;

public record LoginRequest(string Email, string Password);
public record RoleRequest(string Name, Dictionary<string, Perm> Permissions);
public record UserRequest(string Email, string Name, string RoleId, string? Password, bool Active = true);
public record NamedRequest(Localized Name, string? GovernorateId = null, bool Active = true);

public static class AccessEndpoints
{
    public static void MapAdminAccess(this WebApplication app)
    {
        var g = app.MapGroup("/api/admin");

        g.MapPost("/auth/login", (IMongoDatabase db, TokenService tokens, Access access, LoginRequest r) =>
        {
            var col = db.GetCollection<AdminUser>("adminUsers");
            var email = (r.Email ?? "").Trim().ToLowerInvariant();
            var u = col.Find(x => x.Email == email && x.Active).FirstOrDefault();
            // one answer for unknown user, wrong password and locked account (no enumeration)
            var bad = Results.Json(new { error = "invalid_credentials" }, statusCode: 401);
            if (u is null || Lockout.IsLocked(u.LockedUntil)) { Lockout.Burn(r.Password); return bad; }
            if (!Passwords.Verify(r.Password ?? "", u.PasswordHash))
            {
                if (LockoutStore.Fail(col, u.Id, x => x.Failed)) access.Audit(u, "login.locked", "adminUser", u.Id, $"{Lockout.Max} wrong passwords");
                return bad;
            }
            LockoutStore.Reset(col, u.Id);
            access.Audit(u, "login", "adminUser", u.Id);
            return Results.Ok(new { token = tokens.Issue(u) });
        }).RequireRateLimiting("login");

        // server-side sign-out: bumps the session version so the token stops working everywhere, not just in this browser
        g.MapPost("/auth/logout", (HttpContext http, IMongoDatabase db, Access access) =>
        {
            if (access.Resolve(http.User) is { } r) { LockoutStore.Revoke(db.GetCollection<AdminUser>("adminUsers"), r.User.Id); access.Audit(r.User, "logout", "adminUser", r.User.Id); }
            return Results.Ok();
        }).RequireAuthorization();

        g.MapGet("/me", (HttpContext http) =>
        {
            var (u, role) = http.Ctx();
            return new { u.Id, u.Name, u.Email, role = role.Name, permissions = role.Permissions };
        }).Need("dashboardStats");

        g.MapGet("/catalogue", () => Catalogue.All.Select(a => new { a.Key, a.Group, a.Label, a.ViewOnly })).Need("roles");

        g.MapGet("/stats", (IMongoDatabase db) => new
        {
            news = db.GetCollection<Article>("articles").CountDocuments(_ => true),
            products = db.GetCollection<Product>("products").CountDocuments(x => x.Active),
            tradeNames = db.GetCollection<TradeName>("tradeNames").CountDocuments(x => x.Active),
            jobApplications = db.GetCollection<JobApplication>("jobApplications").CountDocuments(_ => true),
            deals = db.GetCollection<QuoteRequest>("quoteRequests").CountDocuments(x => x.Status == "new"),
            users = db.GetCollection<AdminUser>("adminUsers").CountDocuments(x => x.Active),
        }).Need("dashboardStats");

        // --- deals (quote requests) ---
        g.MapGet("/deals", (IMongoDatabase db) => db.GetCollection<QuoteRequest>("quoteRequests").Find(_ => true).SortByDescending(x => x.CreatedAt).Limit(200).ToList()).Need("deals");
        g.MapGet("/job-applications", (IMongoDatabase db) => db.GetCollection<JobApplication>("jobApplications").Find(_ => true).SortByDescending(x => x.CreatedAt).Limit(200).ToList()).Need("jobApplications");

        // --- roles ---
        g.MapGet("/roles", (IMongoDatabase db) =>
        {
            var users = db.GetCollection<AdminUser>("adminUsers").Find(_ => true).ToList();
            return new[] { Catalogue.SuperAdmin() }.Concat(db.GetCollection<Role>("roles").Find(_ => true).ToList())
                .Select(r => new { r.Id, r.Name, r.System, r.Permissions, permissionCount = r.Permissions.Count(p => p.Value.View || p.Value.Manage || p.Value.Delete), users = users.Count(u => u.RoleId == r.Id) });
        }).Need("roles");

        g.MapPost("/roles", (HttpContext http, IMongoDatabase db, RoleRequest r) =>
        {
            var (u, _) = http.Ctx();
            if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Length > 80) return Results.BadRequest(new { error = "name_required" });
            var role = new Role { Id = Guid.NewGuid().ToString("N"), Name = r.Name.Trim(), Permissions = Clean(r.Permissions) };
            db.GetCollection<Role>("roles").InsertOne(role);
            http.RequestServices.GetRequiredService<Access>().Audit(u, "role.create", "role", role.Id, role.Name);
            return Results.Ok(new { role.Id });
        }).Need("roles", "manage");

        g.MapPut("/roles/{id}", (HttpContext http, IMongoDatabase db, string id, RoleRequest r) =>
        {
            var (u, _) = http.Ctx();
            if (id == "super") return Results.BadRequest(new { error = "system_role" });
            var res = db.GetCollection<Role>("roles").UpdateOne(x => x.Id == id, Builders<Role>.Update.Set(x => x.Name, r.Name.Trim()).Set(x => x.Permissions, Clean(r.Permissions)));
            if (res.MatchedCount == 0) return Results.NotFound();
            http.RequestServices.GetRequiredService<Access>().Audit(u, "role.update", "role", id, r.Name);
            return Results.Ok();
        }).Need("roles", "manage");

        g.MapDelete("/roles/{id}", (HttpContext http, IMongoDatabase db, string id) =>
        {
            var (u, _) = http.Ctx();
            if (id == "super") return Results.BadRequest(new { error = "system_role" });
            if (db.GetCollection<AdminUser>("adminUsers").CountDocuments(x => x.RoleId == id) > 0) return Results.BadRequest(new { error = "role_in_use" });
            db.GetCollection<Role>("roles").DeleteOne(x => x.Id == id);
            http.RequestServices.GetRequiredService<Access>().Audit(u, "role.delete", "role", id);
            return Results.Ok();
        }).Need("roles", "delete");

        // --- dashboard users ---
        g.MapGet("/users", (IMongoDatabase db) => db.GetCollection<AdminUser>("adminUsers").Find(_ => true).ToList().Select(x => new { x.Id, x.Email, x.Name, x.RoleId, x.Active })).Need("dashUsers");

        g.MapPost("/users", (HttpContext http, IMongoDatabase db, UserRequest r) =>
        {
            var (me, _) = http.Ctx();
            var email = r.Email?.Trim().ToLowerInvariant() ?? "";
            if (!email.Contains('@') || string.IsNullOrWhiteSpace(r.Name)) return Results.BadRequest(new { error = "invalid" });
            if (PasswordPolicy.Check(r.Password, email) is { } pe) return Results.BadRequest(new { error = pe });
            if (r.RoleId != "super" && db.GetCollection<Role>("roles").CountDocuments(x => x.Id == r.RoleId) == 0) return Results.BadRequest(new { error = "role_invalid" });
            if (db.GetCollection<AdminUser>("adminUsers").CountDocuments(x => x.Email == email) > 0) return Results.BadRequest(new { error = "email_taken" });
            var u = new AdminUser { Id = Guid.NewGuid().ToString("N"), Email = email, Name = r.Name.Trim(), RoleId = r.RoleId, PasswordHash = Passwords.Hash(r.Password), Active = r.Active };
            db.GetCollection<AdminUser>("adminUsers").InsertOne(u);
            http.RequestServices.GetRequiredService<Access>().Audit(me, "user.create", "adminUser", u.Id, email);
            return Results.Ok(new { u.Id });
        }).Need("dashUsers", "manage");

        g.MapPut("/users/{id}", (HttpContext http, IMongoDatabase db, string id, UserRequest r) =>
        {
            var (me, _) = http.Ctx();
            if (id == me.Id && !r.Active) return Results.BadRequest(new { error = "cannot_deactivate_self" });
            var upd = Builders<AdminUser>.Update.Set(x => x.Name, r.Name.Trim()).Set(x => x.RoleId, r.RoleId).Set(x => x.Active, r.Active);
            var users = db.GetCollection<AdminUser>("adminUsers");
            var target = users.Find(x => x.Id == id).FirstOrDefault();
            if (target is null) return Results.NotFound();
            if (!string.IsNullOrEmpty(r.Password)) { if (PasswordPolicy.Check(r.Password, target.Email) is { } pe) return Results.BadRequest(new { error = pe }); upd = upd.Set(x => x.PasswordHash, Passwords.Hash(r.Password)).Set(x => x.Failed, 0).Set(x => x.LockedUntil, null); }
            users.UpdateOne(x => x.Id == id, upd);
            // a new password, a deactivation or a role change signs the person's open sessions out
            if (!string.IsNullOrEmpty(r.Password) || !r.Active) LockoutStore.Revoke(users, id);
            http.RequestServices.GetRequiredService<Access>().Audit(me, "user.update", "adminUser", id);
            return Results.Ok();
        }).Need("dashUsers", "manage");

        // --- audit log ---
        g.MapGet("/audit", (IMongoDatabase db, string? user, string? action, int take = 100) =>
        {
            var f = Builders<AuditEntry>.Filter.Empty;
            if (user is not null) f &= Builders<AuditEntry>.Filter.Eq(x => x.UserId, user);
            if (action is not null) f &= Builders<AuditEntry>.Filter.Regex(x => x.Action, new MongoDB.Bson.BsonRegularExpression("^" + System.Text.RegularExpressions.Regex.Escape(action)));
            return db.GetCollection<AuditEntry>("audit").Find(f).SortByDescending(x => x.At).Limit(Math.Clamp(take, 1, 500)).ToList();
        }).Need("audit");

        // --- home slides (headline, text, button, image per slide) ---
        g.MapGet("/slides", (IMongoDatabase db) => db.GetCollection<Slide>("slides").Find(_ => true).SortBy(x => x.Order).ToList()).Need("slides");
        g.MapPut("/slides/{id}", (HttpContext http, IMongoDatabase db, string id, Slide s) =>
        {
            var (u, _) = http.Ctx();
            var col = db.GetCollection<Slide>("slides");
            var cur = col.Find(x => x.Id == id).FirstOrDefault();
            if (cur is null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(s.Title.Ar) || string.IsNullOrWhiteSpace(s.Title.En)) return Results.BadRequest(new { error = "title_required" });
            if (!s.Href.StartsWith('/') || s.Href.StartsWith("//")) return Results.BadRequest(new { error = "href_invalid" }); // internal links only
            s.Id = id; s.Kind = cur.Kind; // slide 1 stays the live price board
            if (cur.Kind == "board") { s.Order = 0; s.Active = true; }
            col.ReplaceOne(x => x.Id == id, s);
            http.RequestServices.GetRequiredService<Access>().Audit(u, "slide.update", "slide", id, s.Title.Ar);
            return Results.Ok();
        }).Need("slides", "manage");

        // --- products: create + rename (stop/reactivate lives in PriceEndpoints with the trade-name cascade) ---
        g.MapPost("/products", (HttpContext http, IMongoDatabase db, ICatalog cat, NamedRequest r) =>
        {
            var (u, _) = http.Ctx();
            if (string.IsNullOrWhiteSpace(r.Name?.Ar) || string.IsNullOrWhiteSpace(r.Name.En)) return Results.BadRequest(new { error = "name_required" });
            var category = db.GetCollection<Category>("categories").Find(x => x.Active).FirstOrDefault(); // cement is the only category in this phase
            if (category is null) return Results.BadRequest(new { error = "invalid" });
            var slug = Slug(r.Name.En); if (slug.Length == 0) slug = "product";
            if (db.GetCollection<Product>("products").Find(x => x.Slug == slug).Any()) slug += "-" + Guid.NewGuid().ToString("N")[..4];
            var p = new Product { Id = Guid.NewGuid().ToString("N"), CategoryId = category.Id, Name = r.Name, Slug = slug };
            db.GetCollection<Product>("products").InsertOne(p); cat.Invalidate();
            http.RequestServices.GetRequiredService<Access>().Audit(u, "products.create", "products", p.Id, r.Name.Ar);
            return Results.Ok(new { id = p.Id });
        }).Need("products", "manage");
        g.MapPut("/products/{id}", (HttpContext http, IMongoDatabase db, ICatalog cat, string id, NamedRequest r) =>
        {
            var (u, _) = http.Ctx();
            if (string.IsNullOrWhiteSpace(r.Name?.Ar) || string.IsNullOrWhiteSpace(r.Name.En)) return Results.BadRequest(new { error = "name_required" });
            // the slug (public URL) is kept on rename so existing links and search results do not break
            if (db.GetCollection<Product>("products").UpdateOne(x => x.Id == id, Builders<Product>.Update.Set(x => x.Name, r.Name)).MatchedCount == 0) return Results.NotFound();
            cat.Invalidate();
            http.RequestServices.GetRequiredService<Access>().Audit(u, "products.update", "products", id, r.Name.Ar);
            return Results.Ok();
        }).Need("products", "manage");

        // --- cities / areas / sources: create, rename, stop-reactivate ---
        Crud<Governorate>(g, "cities", "governorates", "cities", (n, r) => new Governorate { Id = Guid.NewGuid().ToString("N"), Name = r.Name, Slug = Slug(r.Name.En), Active = true }, (x, r) => { x.Name = r.Name; });
        Crud<Area>(g, "areas", "areas", "areas", (n, r) => new Area { Id = Guid.NewGuid().ToString("N"), GovernorateId = r.GovernorateId ?? "", Name = r.Name }, (x, r) => { x.Name = r.Name; if (r.GovernorateId is not null) x.GovernorateId = r.GovernorateId; });
        Crud<Source>(g, "sources", "sources", "sources", (n, r) => new Source { Id = Guid.NewGuid().ToString("N"), Name = r.Name }, (x, r) => { x.Name = r.Name; });
    }

    static string Slug(string s) => System.Text.RegularExpressions.Regex.Replace(s.Trim().ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
    static Dictionary<string, Perm> Clean(Dictionary<string, Perm> p) =>
        p.Where(kv => Catalogue.All.Any(a => a.Key == kv.Key)).ToDictionary(kv => kv.Key, kv =>
        {
            var vo = Catalogue.All.First(a => a.Key == kv.Key).ViewOnly;
            // manage/delete imply view; view-only resources never get manage/delete
            var m = !vo && kv.Value.Manage; var d = !vo && kv.Value.Delete;
            return new Perm { View = kv.Value.View || m || d, Manage = m, Delete = d };
        });

    // Generic create/update/activate for simple lookups (stop = Active false; history is never filtered by Active).
    static void Crud<TDoc>(RouteGroupBuilder g, string route, string collection, string resource, Func<string, NamedRequest, TDoc> make, Action<TDoc, NamedRequest> apply) where TDoc : class
    {
        g.MapPost($"/{route}", (HttpContext http, IMongoDatabase db, ICatalog cat, NamedRequest r) =>
        {
            var (u, _) = http.Ctx();
            if (string.IsNullOrWhiteSpace(r.Name?.Ar) || string.IsNullOrWhiteSpace(r.Name.En)) return Results.BadRequest(new { error = "name_required" });
            var doc = make("", r);
            db.GetCollection<TDoc>(collection).InsertOne(doc); cat.Invalidate();
            http.RequestServices.GetRequiredService<Access>().Audit(u, $"{route}.create", route, null, r.Name.Ar);
            return Results.Ok(new { id = typeof(TDoc).GetProperty("Id")?.GetValue(doc) as string });
        }).Need(resource, "manage");

        g.MapPut($"/{route}/{{id}}", (HttpContext http, IMongoDatabase db, ICatalog cat, string id, NamedRequest r) =>
        {
            var (u, _) = http.Ctx();
            var col = db.GetCollection<TDoc>(collection);
            var doc = col.Find(MongoDB.Driver.Builders<TDoc>.Filter.Eq("_id", id)).FirstOrDefault();
            if (doc is null) return Results.NotFound();
            apply(doc, r);
            col.ReplaceOne(MongoDB.Driver.Builders<TDoc>.Filter.Eq("_id", id), doc); cat.Invalidate();
            http.RequestServices.GetRequiredService<Access>().Audit(u, $"{route}.update", route, id, r.Name.Ar);
            return Results.Ok();
        }).Need(resource, "manage");

        foreach (var (verb, active) in new[] { ("stop", false), ("reactivate", true) })
            g.MapPost($"/{route}/{{id}}/{verb}", (HttpContext http, IMongoDatabase db, ICatalog cat, string id) =>
            {
                var (u, _) = http.Ctx();
                var res = db.GetCollection<TDoc>(collection).UpdateOne(MongoDB.Driver.Builders<TDoc>.Filter.Eq("_id", id), MongoDB.Driver.Builders<TDoc>.Update.Set("Active", active));
                if (res.MatchedCount == 0) return Results.NotFound();
                cat.Invalidate();
                http.RequestServices.GetRequiredService<Access>().Audit(u, $"{route}.{verb}", route, id);
                return Results.Ok();
            }).Need("stopReactivate", "manage");
    }
}
