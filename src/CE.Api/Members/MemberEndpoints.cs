using System.Text;
using ClosedXML.Excel;
using CE.Api.Admin;
using CE.Api.Domain;
using CE.Api.Security;
using MongoDB.Driver;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace CE.Api.Members;

public record RegisterBody(string Email, string Name, string? Phone, string? Company, string Password);
public record MemberLogin(string Email, string Password);
public record ProfileBody(string Name, string Phone, string Company);
public record PasswordBody(string Current, string New);
public record RenewalBody(string? PlanId, string? Message);
public record AlertBody(string? ProductId, string? GovernorateId, string Kind, decimal? Threshold, string Channel);

public static class MemberEndpoints
{
    static bool Day(string? s, out DateOnly d) => DateOnly.TryParseExact(s, "yyyy-MM-dd", out d);
    static readonly string[] Kinds = ["below", "above", "rise", "fall", "change"];

    public static void MapMember(this WebApplication app)
    {
        var g = app.MapGroup("/api/member");

        // ---- session ----
        g.MapPost("/login", (IMongoDatabase db, TokenService tokens, MemberLogin r) =>
        {
            var email = (r.Email ?? "").Trim().ToLowerInvariant();
            var col = db.GetCollection<Member>("members");
            var m = col.Find(x => x.Email == email).FirstOrDefault();
            // same answer for unknown email, wrong password, disabled and locked account
            var bad = Results.Json(new { error = "invalid_credentials" }, statusCode: 401);
            if (m is null || !m.Active || Lockout.IsLocked(m.LockedUntil) || string.IsNullOrEmpty(r.Password)) { Lockout.Burn(r.Password); return bad; }
            if (!Passwords.Verify(r.Password, m.PasswordHash)) { LockoutStore.Fail(col, m.Id, x => x.Failed); return bad; }
            LockoutStore.Reset(col, m.Id);
            col.UpdateOne(x => x.Id == m.Id, Builders<Member>.Update.Set(x => x.LastLoginAt, DateTime.UtcNow));
            return Results.Ok(new { token = tokens.IssueMember(m) });
        }).RequireRateLimiting("login");

        // public sign-up: free account. Paid features still need an admin-activated subscription (payment is offline).
        g.MapPost("/register", (IMongoDatabase db, TokenService tokens, RegisterBody b) =>
        {
            var email = (b.Email ?? "").Trim().ToLowerInvariant();
            if (email.Length > 160 || !email.Contains('@') || email.Contains(' ') || string.IsNullOrWhiteSpace(b.Name) || b.Name.Length > 120 || (b.Phone ?? "").Length > 30 || (b.Company ?? "").Length > 160) return Results.BadRequest(new { error = "invalid" });
            if (PasswordPolicy.Check(b.Password, email) is { } pe) return Results.BadRequest(new { error = pe });
            var m = new Member { Id = Guid.NewGuid().ToString("N"), Email = email, Name = b.Name.Trim(), Phone = (b.Phone ?? "").Trim(), Company = (b.Company ?? "").Trim(), PasswordHash = Passwords.Hash(b.Password), CreatedAt = DateTime.UtcNow, LastLoginAt = DateTime.UtcNow };
            try { db.GetCollection<Member>("members").InsertOne(m); }
            catch (MongoWriteException e) when (e.WriteError.Category == ServerErrorCategory.DuplicateKey) { return Results.BadRequest(new { error = "email_taken" }); }
            return Results.Ok(new { token = tokens.IssueMember(m) });
        }).RequireRateLimiting("register");

        // server-side sign-out: the session version changes, so the token stops working on every device
        g.MapPost("/logout", (HttpContext http, IMongoDatabase db) =>
        {
            var (m, _) = http.Who();
            LockoutStore.Revoke(db.GetCollection<Member>("members"), m.Id);
            return Results.Ok();
        }).NeedMember();

        g.MapGet("/me", (HttpContext http, IMongoDatabase db) =>
        {
            var (m, _) = http.Who();
            return Results.Ok(new { m.Id, m.Name, m.Email, m.Phone, m.Company, subscription = MemberCore.Status(db, m.Id, PriceEndpoints.Today()) });
        }).NeedMember();

        g.MapPut("/me", (HttpContext http, IMongoDatabase db, ProfileBody b) =>
        {
            var (m, _) = http.Who();
            if (string.IsNullOrWhiteSpace(b.Name) || b.Name.Length > 120 || (b.Phone ?? "").Length > 30 || (b.Company ?? "").Length > 160) return Results.BadRequest(new { error = "invalid" });
            db.GetCollection<Member>("members").UpdateOne(x => x.Id == m.Id, Builders<Member>.Update.Set(x => x.Name, b.Name.Trim()).Set(x => x.Phone, (b.Phone ?? "").Trim()).Set(x => x.Company, (b.Company ?? "").Trim()));
            return Results.Ok();
        }).NeedMember();

        g.MapPost("/password", (HttpContext http, IMongoDatabase db, TokenService tokens, PasswordBody b) =>
        {
            var (m, _) = http.Who();
            if (!Passwords.Verify(b.Current ?? "", m.PasswordHash)) return Results.BadRequest(new { error = "wrong_password" });
            if (PasswordPolicy.Check(b.New, m.Email) is { } pe) return Results.BadRequest(new { error = pe });
            var col = db.GetCollection<Member>("members");
            col.UpdateOne(x => x.Id == m.Id, Builders<Member>.Update.Set(x => x.PasswordHash, Passwords.Hash(b.New)));
            LockoutStore.Revoke(col, m.Id); // every other device is signed out; this one gets a fresh token
            return Results.Ok(new { token = tokens.IssueMember(col.Find(x => x.Id == m.Id).First()) });
        }).NeedMember().RequireRateLimiting("login");

        g.MapPost("/renewal", (HttpContext http, IMongoDatabase db, RenewalBody b) =>
        {
            var (m, _) = http.Who();
            var col = db.GetCollection<SubscriptionRequest>("subscriptionRequests");
            if (col.Find(x => x.MemberId == m.Id && x.Status == "new").Any()) return Results.Ok(new { ok = true, duplicate = true }); // one open request at a time
            col.InsertOne(new SubscriptionRequest { Id = Guid.NewGuid().ToString("N"), MemberId = m.Id, Name = m.Name, Email = m.Email, Phone = m.Phone, Company = m.Company, PlanId = MemberCore.Clean(b.PlanId, 40), Message = MemberCore.Clean(b.Message, 1000), CreatedAt = DateTime.UtcNow });
            return Results.Ok(new { ok = true });
        }).NeedMember().RequireRateLimiting("forms");

        g.MapGet("/subscriptions", (HttpContext http, IMongoDatabase db) =>
            db.GetCollection<Subscription>("subscriptions").Find(x => x.MemberId == http.Who().Member.Id).ToList().OrderByDescending(s => s.Start)
                .Select(s => new { s.Id, plan = s.PlanName, start = s.Start.ToString("yyyy-MM-dd"), end = s.End.ToString("yyyy-MM-dd"), cancelled = s.CancelledAt != null })).NeedMember();

        // ---- premium: history, compare, export, alerts, reports (a live subscription is required, checked per request) ----
        g.MapGet("/lookups", (IMongoDatabase db) => new
        {
            products = db.GetCollection<Product>("products").Find(x => x.Active).ToList().Select(p => new { p.Id, p.Name }),
            governorates = db.GetCollection<Governorate>("governorates").Find(x => x.Active).ToList().Select(x => new { x.Id, x.Name }),
        }).NeedMember(true);

        g.MapGet("/summary", (HttpContext http, IMongoDatabase db, string? productId) =>
        {
            var (m, _) = http.Who(); var today = PriceEndpoints.Today();
            var (now, prev) = MemberCore.LatestTwo(db, productId, null, today);
            var alerts = db.GetCollection<PriceAlert>("alerts").Find(a => a.MemberId == m.Id).ToList();
            var week = DateTime.UtcNow.AddDays(-7);
            return Results.Ok(new
            {
                avg = now?.Avg, date = now?.Date, change = now is not null && prev is not null ? now.Avg - prev.Avg : (decimal?)null,
                alertsActive = alerts.Count(a => a.Active), alertsFiredWeek = alerts.Count(a => a.LastFiredAt >= week),
                notifications = db.GetCollection<Notification>("notifications").Find(n => n.MemberId == m.Id).SortByDescending(n => n.CreatedAt).Limit(8).ToList(),
            });
        }).NeedMember(true);

        g.MapGet("/series", (IMongoDatabase db, string? productId, string? tradeNameId, string? governorateId, string from, string to) =>
        {
            if (!Day(from, out var f) || !Day(to, out var t) || t < f || t > PriceEndpoints.Today() || t.DayNumber - f.DayNumber > 800) return Results.BadRequest(new { error = "bad_range" });
            if (string.IsNullOrEmpty(productId) && string.IsNullOrEmpty(tradeNameId)) return Results.BadRequest(new { error = "invalid" });
            return Results.Ok(MemberCore.Series(db, productId.OrNull(), tradeNameId.OrNull(), governorateId.OrNull(), f, t));
        }).NeedMember(true);

        foreach (var ext in new[] { "xlsx", "csv" })
            g.MapGet($"/export.{ext}", (IMongoDatabase db, string? productId, string? governorateId, string from, string to) =>
            {
                if (!Day(from, out var f) || !Day(to, out var t) || t < f || t > PriceEndpoints.Today() || t.DayNumber - f.DayNumber > 800) return Results.BadRequest(new { error = "bad_range" });
                var rows = ReportEndpoints.Load(db, f, t, productId.OrNull(), governorateId.OrNull(), null).Take(50_000).ToList();
                string[] heads = ["التاريخ", "المنتج", "الشركة", "الاسم التجاري", "المدينة", "المنطقة", "الحد الأدنى", "الحد الأعلى", "المتوسط"];
                var name = $"prices-{f:yyyy-MM-dd}_{t:yyyy-MM-dd}";
                if (ext == "csv")
                {
                    static string Q(string v) => "\"" + MemberCore.Safe(v).Replace("\"", "\"\"") + "\"";
                    var sb = new StringBuilder("\uFEFF" + string.Join(",", heads.Select(Q)) + "\r\n");
                    foreach (var r in rows) sb.Append(string.Join(",", [Q(r.Date.ToString("yyyy-MM-dd")), Q(r.Product), Q(r.Company), Q(r.Name), Q(r.City), Q(r.Area), r.Low.ToString("0"), r.High.ToString("0"), r.Avg.ToString("0")])).Append("\r\n");
                    return Results.File(new UTF8Encoding(false).GetBytes(sb.ToString()), "text/csv; charset=utf-8", name + ".csv");
                }
                var wb = new XLWorkbook(); var ws = wb.AddWorksheet("الأسعار"); ws.RightToLeft = true;
                for (var i = 0; i < heads.Length; i++) { ws.Cell(1, i + 1).Value = heads[i]; ws.Cell(1, i + 1).Style.Font.Bold = true; }
                for (var i = 0; i < rows.Count; i++)
                {
                    var r = rows[i]; var n = i + 2;
                    ws.Cell(n, 1).Value = r.Date.ToDateTime(TimeOnly.MinValue); ws.Cell(n, 1).Style.DateFormat.Format = "yyyy-mm-dd";
                    foreach (var (c, v) in new[] { (2, r.Product), (3, r.Company), (4, r.Name), (5, r.City), (6, r.Area) }) { ws.Cell(n, c).Value = v; ws.Cell(n, c).Style.NumberFormat.Format = "@"; }
                    ws.Cell(n, 7).Value = r.Low; ws.Cell(n, 8).Value = r.High; ws.Cell(n, 9).Value = r.Avg;
                }
                ws.SheetView.FreezeRows(1); ws.Columns().AdjustToContents();
                var ms = new MemoryStream(); wb.SaveAs(ms); ms.Position = 0;
                return Results.File(ms, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name + ".xlsx");
            }).NeedMember(true);

        g.MapMemberAnalytics();

        // ---- alerts ----
        string? CheckAlert(AlertBody b) =>
            !Kinds.Contains(b.Kind) ? "invalid" : b.Channel is not ("app" or "email" or "whatsapp") ? "invalid"
            : b.Kind != "change" && (b.Threshold is null or <= 0 or > 1_000_000) ? "invalid" : null;

        g.MapGet("/alerts", (HttpContext http, IMongoDatabase db) => db.GetCollection<PriceAlert>("alerts").Find(a => a.MemberId == http.Who().Member.Id).ToList().OrderByDescending(a => a.CreatedAt)).NeedMember(true);
        g.MapPost("/alerts", (HttpContext http, IMongoDatabase db, AlertBody b) =>
        {
            var (m, _) = http.Who(); var col = db.GetCollection<PriceAlert>("alerts");
            if (CheckAlert(b) is { } e) return Results.BadRequest(new { error = e });
            if (col.CountDocuments(a => a.MemberId == m.Id) >= 20) return Results.BadRequest(new { error = "too_many" });
            col.InsertOne(new PriceAlert { Id = Guid.NewGuid().ToString("N"), MemberId = m.Id, ProductId = b.ProductId.OrNull(), GovernorateId = b.GovernorateId.OrNull(), Kind = b.Kind, Threshold = b.Kind == "change" ? null : b.Threshold, Channel = b.Channel, CreatedAt = DateTime.UtcNow });
            return Results.Ok();
        }).NeedMember(true);
        g.MapPut("/alerts/{id}/active", (HttpContext http, IMongoDatabase db, string id, ActiveBody b) =>
            db.GetCollection<PriceAlert>("alerts").UpdateOne(a => a.Id == id && a.MemberId == http.Who().Member.Id, Builders<PriceAlert>.Update.Set(a => a.Active, b.Active)).MatchedCount == 0 ? Results.NotFound() : Results.Ok()).NeedMember(true);
        g.MapDelete("/alerts/{id}", (HttpContext http, IMongoDatabase db, string id) =>
            db.GetCollection<PriceAlert>("alerts").DeleteOne(a => a.Id == id && a.MemberId == http.Who().Member.Id).DeletedCount == 0 ? Results.NotFound() : Results.Ok()).NeedMember(true);
        g.MapPost("/notifications/read", (HttpContext http, IMongoDatabase db) =>
        {
            db.GetCollection<Notification>("notifications").UpdateMany(n => n.MemberId == http.Who().Member.Id && !n.Read, Builders<Notification>.Update.Set(n => n.Read, true));
            return Results.Ok();
        }).NeedMember(true);

        // ---- monthly reports (PDF, generated on demand from the price data) ----
        g.MapGet("/reports", (IMongoDatabase db) =>
        {
            var today = PriceEndpoints.Today(); var list = new List<object>();
            for (var i = 0; i < 12; i++) { var d = new DateOnly(today.Year, today.Month, 1).AddMonths(-i); list.Add(new { month = d.ToString("yyyy-MM"), partial = i == 0 }); }
            return list;
        }).NeedMember(true);

        g.MapGet("/reports/{month}.pdf", (IMongoDatabase db, string month) =>
        {
            if (!DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", out var first) || first > PriceEndpoints.Today() || first < PriceEndpoints.Today().AddMonths(-24)) return Results.BadRequest(new { error = "bad_date" });
            var last = first.AddMonths(1).AddDays(-1); if (last > PriceEndpoints.Today()) last = PriceEndpoints.Today();
            var pFirst = first.AddMonths(-1); var pLast = first.AddDays(-1);
            var products = db.GetCollection<Product>("products").Find(_ => true).ToList(); var govs = db.GetCollection<Governorate>("governorates").Find(_ => true).ToList();
            var lines = new List<string[]>();
            foreach (var p in products) foreach (var gv in govs)
            {
                var cur = MemberCore.Series(db, p.Id, null, gv.Id, first, last); if (cur.Count == 0) continue;
                var prev = MemberCore.Series(db, p.Id, null, gv.Id, pFirst, pLast);
                var avg = Math.Round(cur.Average(x => x.Avg), 0); var pAvg = prev.Count == 0 ? (decimal?)null : Math.Round(prev.Average(x => x.Avg), 0);
                lines.Add([p.Name.Ar, gv.Name.Ar, avg.ToString("N0"), cur.Min(x => x.Low).ToString("N0"), cur.Max(x => x.High).ToString("N0"), pAvg is null ? "—" : $"{(avg - pAvg.Value) / pAvg.Value * 100:+0.0;-0.0;0.0}%", cur.Count.ToString()]);
            }
            ReportEndpoints.InitPdf();
            var pdf = Document.Create(doc => doc.Page(pg =>
            {
                pg.Size(PageSizes.A4); pg.Margin(28); pg.ContentFromRightToLeft(); pg.DefaultTextStyle(x => x.FontSize(10).FontFamily("Alexandria"));
                pg.Header().Column(c => { c.Item().Text("أسمنت مصر — التقرير الشهري للأسعار").FontSize(16).Bold(); c.Item().Text($"{first:yyyy-MM}  ·  متوسط السعر اليومي (جنيه / طن)").FontSize(10); });
                pg.Content().PaddingTop(12).Table(t =>
                {
                    t.ColumnsDefinition(c => { c.RelativeColumn(3); c.RelativeColumn(2); c.RelativeColumn(2); c.RelativeColumn(2); c.RelativeColumn(2); c.RelativeColumn(2); c.ConstantColumn(40); });
                    t.Header(h => { foreach (var x in new[] { "المنتج", "المحافظة", "المتوسط", "الأدنى", "الأعلى", "عن الشهر السابق", "أيام" }) h.Cell().Background("#E5FBFF").Padding(4).Text(x).Bold(); });
                    foreach (var l in lines) foreach (var x in l) t.Cell().BorderBottom(0.5f).BorderColor("#cccccc").Padding(4).Text(x);
                });
                pg.Footer().Text("الأسعار تُحدَّث يوميًا وعند كل تغيير. أسمنت مصر — cementegypt.com").FontSize(8);
            })).GeneratePdf();
            return Results.File(pdf, "application/pdf", $"cement-egypt-report-{first:yyyy-MM}.pdf");
        }).NeedMember(true);

        // ---- public: request a subscription (no account needed) ----
        app.MapPost("/api/public/subscription-requests", (IMongoDatabase db, SubscriptionRequest r) =>
        {
            static bool Ok(string? s, int max, bool req = true) => string.IsNullOrWhiteSpace(s) ? !req : s.Length <= max;
            if (!Ok(r.Name, 120) || !Ok(r.Phone, 30) || !Ok(r.Email, 160, false) || !Ok(r.Company, 160, false) || !Ok(r.PlanId, 40, false) || !Ok(r.Message, 1000, false)) return Results.BadRequest(new { error = "invalid" });
            r.Id = Guid.NewGuid().ToString("N"); r.MemberId = null; r.CreatedAt = DateTime.UtcNow; r.Status = "new";
            db.GetCollection<SubscriptionRequest>("subscriptionRequests").InsertOne(r);
            return Results.Ok(new { ok = true });
        }).RequireRateLimiting("forms");
    }

    static string? OrNull(this string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
public record ActiveBody(bool Active);
