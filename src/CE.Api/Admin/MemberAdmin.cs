using System.Security.Cryptography;
using CE.Api.Domain;
using CE.Api.Security;
using CE.Api.Members;
using MongoDB.Driver;

namespace CE.Api.Admin;

public record MemberBody(string Email, string Name, string? Phone, string? Company, string? Notes, string? Password);
public record ActivateBody(string PlanId, string Start, string? End, decimal? AmountPaid, string? Note);
public record ExtendBody(string End);
public record CancelBody(string? Reason);
public record RequestStatusBody(string Status);

/// <summary>Members, subscriptions, plans and subscription requests. Payment is offline: an admin activates a subscription with start/end dates.
/// Every action is permission-checked on the server and audit-logged.</summary>
public static class MemberAdmin
{
    static bool Day(string? s, out DateOnly d) => DateOnly.TryParseExact(s, "yyyy-MM-dd", out d);
    static string NewPassword() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(12)).Replace('/', 'x').Replace('+', 'y');
    static bool Mail(string e) => e.Length <= 160 && e.Contains('@') && !e.Contains(' ');

    public static void MapAdminMembers(this WebApplication app)
    {
        var db0 = app.Services.GetRequiredService<IMongoDatabase>();
        db0.GetCollection<Member>("members").Indexes.CreateOne(new CreateIndexModel<Member>(Builders<Member>.IndexKeys.Ascending(m => m.Email), new CreateIndexOptions { Unique = true }));
        var g = app.MapGroup("/api/admin");

        g.MapGet("/members", (IMongoDatabase db) =>
        {
            var today = PriceEndpoints.Today();
            return db.GetCollection<Member>("members").Find(_ => true).ToList().OrderByDescending(m => m.CreatedAt)
                .Select(m => new { m.Id, m.Email, m.Name, m.Phone, m.Company, m.Notes, m.Active, createdAt = m.CreatedAt, lastLoginAt = m.LastLoginAt, subscription = MemberCore.Status(db, m.Id, today) });
        }).Need("siteUsers");

        g.MapPost("/members", (HttpContext http, IMongoDatabase db, MemberBody b) =>
        {
            var (u, _) = http.Ctx(); var email = (b.Email ?? "").Trim().ToLowerInvariant();
            if (!Mail(email) || string.IsNullOrWhiteSpace(b.Name) || b.Name.Length > 120 || (b.Phone ?? "").Length > 30 || (b.Company ?? "").Length > 160 || (b.Notes ?? "").Length > 1000) return Results.BadRequest(new { error = "invalid" });
            if (!string.IsNullOrEmpty(b.Password) && PasswordPolicy.Check(b.Password, email) is { } pe) return Results.BadRequest(new { error = pe });
            var pw = string.IsNullOrEmpty(b.Password) ? NewPassword() : b.Password;
            var m = new Member { Id = Guid.NewGuid().ToString("N"), Email = email, Name = b.Name.Trim(), Phone = (b.Phone ?? "").Trim(), Company = (b.Company ?? "").Trim(), Notes = (b.Notes ?? "").Trim(), PasswordHash = Passwords.Hash(pw), CreatedAt = DateTime.UtcNow };
            try { db.GetCollection<Member>("members").InsertOne(m); } catch (MongoWriteException e) when (e.WriteError.Category == ServerErrorCategory.DuplicateKey) { return Results.BadRequest(new { error = "email_taken" }); }
            http.RequestServices.GetRequiredService<Access>().Audit(u, "member.create", "member", m.Id, email);
            return Results.Ok(new { id = m.Id, password = string.IsNullOrEmpty(b.Password) ? pw : null }); // generated password is shown once, never stored in clear
        }).Need("siteUsers", "manage");

        g.MapPut("/members/{id}", (HttpContext http, IMongoDatabase db, string id, MemberBody b) =>
        {
            var (u, _) = http.Ctx(); var email = (b.Email ?? "").Trim().ToLowerInvariant();
            if (!Mail(email) || string.IsNullOrWhiteSpace(b.Name) || b.Name.Length > 120 || (b.Phone ?? "").Length > 30 || (b.Company ?? "").Length > 160 || (b.Notes ?? "").Length > 1000) return Results.BadRequest(new { error = "invalid" });
            try
            {
                var r = db.GetCollection<Member>("members").UpdateOne(m => m.Id == id, Builders<Member>.Update.Set(m => m.Email, email).Set(m => m.Name, b.Name.Trim()).Set(m => m.Phone, (b.Phone ?? "").Trim()).Set(m => m.Company, (b.Company ?? "").Trim()).Set(m => m.Notes, (b.Notes ?? "").Trim()));
                if (r.MatchedCount == 0) return Results.NotFound();
            }
            catch (MongoWriteException e) when (e.WriteError.Category == ServerErrorCategory.DuplicateKey) { return Results.BadRequest(new { error = "email_taken" }); }
            http.RequestServices.GetRequiredService<Access>().Audit(u, "member.update", "member", id, email);
            return Results.Ok();
        }).Need("siteUsers", "manage");

        foreach (var (verb, active) in new[] { ("deactivate", false), ("activate", true) })
            g.MapPost($"/members/{{id}}/{verb}", (HttpContext http, IMongoDatabase db, string id) =>
            {
                var (u, _) = http.Ctx();
                if (db.GetCollection<Member>("members").UpdateOne(m => m.Id == id, Builders<Member>.Update.Set(m => m.Active, active).Inc(m => m.TokenVersion, 1)).MatchedCount == 0) return Results.NotFound();
                http.RequestServices.GetRequiredService<Access>().Audit(u, $"member.{verb}", "member", id);
                return Results.Ok();
            }).Need("siteUsers", "manage");

        g.MapPost("/members/{id}/reset-password", (HttpContext http, IMongoDatabase db, string id) =>
        {
            var (u, _) = http.Ctx(); var pw = NewPassword();
            if (db.GetCollection<Member>("members").UpdateOne(m => m.Id == id, Builders<Member>.Update.Set(m => m.PasswordHash, Passwords.Hash(pw)).Set(m => m.Failed, 0).Set(m => m.LockedUntil, null).Inc(m => m.TokenVersion, 1)).MatchedCount == 0) return Results.NotFound();
            http.RequestServices.GetRequiredService<Access>().Audit(u, "member.resetPassword", "member", id);
            return Results.Ok(new { password = pw });
        }).Need("siteUsers", "manage");

        // ---- subscriptions ----
        g.MapGet("/members/{id}/subscriptions", (IMongoDatabase db, string id) =>
            db.GetCollection<Subscription>("subscriptions").Find(s => s.MemberId == id).ToList().OrderByDescending(s => s.Start)
                .Select(s => new { s.Id, plan = s.PlanName, start = s.Start.ToString("yyyy-MM-dd"), end = s.End.ToString("yyyy-MM-dd"), s.AmountPaid, s.Note, s.ActivatedBy, s.ActivatedAt, cancelled = s.CancelledAt != null, s.CancelledReason })).Need("subscriptions");

        g.MapPost("/members/{id}/subscriptions", (HttpContext http, IMongoDatabase db, string id, ActivateBody b) =>
        {
            var (u, _) = http.Ctx();
            if (!db.GetCollection<Member>("members").Find(m => m.Id == id).Any()) return Results.NotFound();
            var plan = db.GetCollection<Plan>("plans").Find(p => p.Id == b.PlanId).FirstOrDefault();
            if (plan is null) return Results.BadRequest(new { error = "plan_invalid" });
            if (!Day(b.Start, out var start)) return Results.BadRequest(new { error = "bad_date" });
            DateOnly end;
            if (string.IsNullOrEmpty(b.End)) end = start.AddDays(plan.Days - 1); else if (!Day(b.End, out end)) return Results.BadRequest(new { error = "bad_date" });
            if (end < start || end.DayNumber - start.DayNumber > 3660) return Results.BadRequest(new { error = "range_order" });
            if (b.AmountPaid is < 0 || (b.Note ?? "").Length > 500) return Results.BadRequest(new { error = "invalid" });
            // periods of one member never overlap: extend the current one or start the next one after it ends
            var clash = db.GetCollection<Subscription>("subscriptions").Find(s => s.MemberId == id && s.CancelledAt == null).ToList().Any(s => start <= s.End && end >= s.Start);
            if (clash) return Results.BadRequest(new { error = "overlap" });
            var sub = new Subscription { Id = Guid.NewGuid().ToString("N"), MemberId = id, PlanId = plan.Id, PlanName = plan.Name, Start = start, End = end, ActivatedBy = u.Name, ActivatedAt = DateTime.UtcNow, AmountPaid = b.AmountPaid, Note = (b.Note ?? "").Trim() };
            db.GetCollection<Subscription>("subscriptions").InsertOne(sub);
            // an open request from this member is handled by this activation
            db.GetCollection<SubscriptionRequest>("subscriptionRequests").UpdateMany(r => r.MemberId == id && r.Status == "new", Builders<SubscriptionRequest>.Update.Set(r => r.Status, "handled"));
            http.RequestServices.GetRequiredService<Access>().Audit(u, "subscription.activate", "member", id, $"{plan.Name.Ar} {start:yyyy-MM-dd}..{end:yyyy-MM-dd}");
            return Results.Ok(new { id = sub.Id });
        }).Need("subscriptions", "manage");

        g.MapPost("/subscriptions/{id}/extend", (HttpContext http, IMongoDatabase db, string id, ExtendBody b) =>
        {
            var (u, _) = http.Ctx(); var col = db.GetCollection<Subscription>("subscriptions");
            var s = col.Find(x => x.Id == id).FirstOrDefault(); if (s is null) return Results.NotFound();
            if (!Day(b.End, out var end) || end < s.Start || end.DayNumber - s.Start.DayNumber > 3660) return Results.BadRequest(new { error = "range_order" });
            if (col.Find(x => x.MemberId == s.MemberId && x.Id != id && x.CancelledAt == null).ToList().Any(x => s.Start <= x.End && end >= x.Start)) return Results.BadRequest(new { error = "overlap" });
            col.UpdateOne(x => x.Id == id, Builders<Subscription>.Update.Set(x => x.End, end));
            http.RequestServices.GetRequiredService<Access>().Audit(u, "subscription.extend", "member", s.MemberId, $"{s.End:yyyy-MM-dd} -> {end:yyyy-MM-dd}");
            return Results.Ok();
        }).Need("subscriptions", "manage");

        g.MapPost("/subscriptions/{id}/cancel", (HttpContext http, IMongoDatabase db, string id, CancelBody b) =>
        {
            var (u, _) = http.Ctx(); var col = db.GetCollection<Subscription>("subscriptions");
            var s = col.Find(x => x.Id == id).FirstOrDefault(); if (s is null) return Results.NotFound();
            col.UpdateOne(x => x.Id == id, Builders<Subscription>.Update.Set(x => x.CancelledAt, DateTime.UtcNow).Set(x => x.CancelledReason, MemberCore.Clean(b.Reason, 300)));
            http.RequestServices.GetRequiredService<Access>().Audit(u, "subscription.cancel", "member", s.MemberId, b.Reason);
            return Results.Ok();
        }).Need("subscriptions", "manage");

        // ---- plans (price may be empty = "to be set") ----
        ContentAdmin.Crud<Plan>(g, "plans", "plans", "plans", x => x.Id, (x, i) => x.Id = i,
            x => ContentAdmin.Both(x.Name, 80) ?? (x.Days is < 1 or > 3660 ? "invalid" : null) ?? (x.Price is < 0 ? "invalid" : null),
            onCreate: (x, db) => x.Order = (int)db.GetCollection<Plan>("plans").CountDocuments(_ => true), onUpdate: (x, old) => x.Order = old.Order, order: l => l.OrderBy(p => p.Order), invalidate: false);

        // ---- subscription requests ----
        g.MapGet("/subscription-requests", (IMongoDatabase db) => db.GetCollection<SubscriptionRequest>("subscriptionRequests").Find(_ => true).SortByDescending(r => r.CreatedAt).Limit(300).ToList()).Need("subscriptionRequests");
        g.MapPut("/subscription-requests/{id}/status", (HttpContext http, IMongoDatabase db, string id, RequestStatusBody b) =>
        {
            var (u, _) = http.Ctx();
            if (b.Status is not ("new" or "handled" or "rejected")) return Results.BadRequest(new { error = "invalid" });
            if (db.GetCollection<SubscriptionRequest>("subscriptionRequests").UpdateOne(r => r.Id == id, Builders<SubscriptionRequest>.Update.Set(r => r.Status, b.Status)).MatchedCount == 0) return Results.NotFound();
            http.RequestServices.GetRequiredService<Access>().Audit(u, "subscriptionRequest.status", "subscriptionRequest", id, b.Status);
            return Results.Ok();
        }).Need("subscriptionRequests", "manage");
    }
}
