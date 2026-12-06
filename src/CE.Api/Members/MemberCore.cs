using System.Security.Claims;
using CE.Api.Admin;
using CE.Api.Domain;
using Microsoft.AspNetCore.Authentication;
using MongoDB.Driver;

namespace CE.Api.Members;

public record Point(string Date, decimal Avg, decimal Low, decimal High);

public static class MemberCore
{
    public const string Key = "ce.member.ctx";

    /// <summary>The subscription that grants access today (started, not ended, not cancelled), or null.</summary>
    public static Subscription? Current(IMongoDatabase db, string memberId, DateOnly today) =>
        db.GetCollection<Subscription>("subscriptions").Find(x => x.MemberId == memberId && x.CancelledAt == null).ToList()
            .Where(s => s.Start <= today && today <= s.End).OrderByDescending(s => s.End).FirstOrDefault();

    public static object Status(IMongoDatabase db, string memberId, DateOnly today)
    {
        var all = db.GetCollection<Subscription>("subscriptions").Find(x => x.MemberId == memberId).ToList().OrderByDescending(s => s.End).ToList();
        var cur = all.FirstOrDefault(s => s.CancelledAt == null && s.Start <= today && today <= s.End);
        var upcoming = all.FirstOrDefault(s => s.CancelledAt == null && s.Start > today);
        var last = all.FirstOrDefault();
        return new
        {
            state = cur is not null ? "active" : upcoming is not null ? "upcoming" : last is null ? "none" : last.CancelledAt is not null ? "cancelled" : "expired",
            plan = (cur ?? upcoming ?? last)?.PlanName,
            start = (cur ?? upcoming ?? last)?.Start.ToString("yyyy-MM-dd"), end = (cur ?? upcoming ?? last)?.End.ToString("yyyy-MM-dd"),
            daysLeft = cur is null ? (int?)null : cur.End.DayNumber - today.DayNumber,
        };
    }

    /// <summary>Daily average / lowest / highest of the matching prices. Stopped trade names are kept: history is never filtered on Active.</summary>
    public static List<Point> Series(IMongoDatabase db, string? productId, string? tradeNameId, string? governorateId, DateOnly from, DateOnly to)
    {
        var tns = db.GetCollection<TradeName>("tradeNames").Find(x => (productId == null || x.ProductId == productId) && (tradeNameId == null || x.Id == tradeNameId)).ToList().Select(x => x.Id).ToList();
        if (tns.Count == 0) return [];
        var prices = db.GetCollection<PriceEntry>("prices").Find(x => !x.Deleted && tns.Contains(x.TradeNameId) && (governorateId == null || x.GovernorateId == governorateId)).ToList()
            .Where(x => x.Date >= from && x.Date <= to);
        return prices.GroupBy(x => x.Date).OrderBy(g => g.Key)
            .Select(g => new Point(g.Key.ToString("yyyy-MM-dd"), Math.Round(g.Average(x => (x.Low + x.High) / 2), 0), g.Min(x => x.Low), g.Max(x => x.High))).ToList();
    }

    /// <summary>Latest two daily points up to today, for "today's average" and "change since the previous day".</summary>
    public static (Point? Now, Point? Prev) LatestTwo(IMongoDatabase db, string? productId, string? governorateId, DateOnly today)
    {
        var s = Series(db, productId, null, governorateId, today.AddDays(-45), today);
        return (s.Count > 0 ? s[^1] : null, s.Count > 1 ? s[^2] : null);
    }

    public static string Clean(string? s, int max) => (s ?? "").Trim().Length > max ? (s ?? "").Trim()[..max] : (s ?? "").Trim();
    /// <summary>Spreadsheet/CSV cells starting with = + - @ are neutralised so imported names can never run as formulas.</summary>
    public static string Safe(string s) => s.Length > 0 && "=+-@\t\r".Contains(s[0]) ? "'" + s : s;
}

public static class MemberGuard
{
    /// <summary>Requires a signed-in active member (scheme "Member"). With premium: also an active subscription today, enforced here on the server.</summary>
    public static RouteHandlerBuilder NeedMember(this RouteHandlerBuilder b, bool premium = false) =>
        b.AddEndpointFilter(async (ctx, next) =>
        {
            var http = ctx.HttpContext;
            var auth = await http.AuthenticateAsync("Member");
            var id = auth.Principal?.FindFirstValue("sub");
            if (!auth.Succeeded || id is null) return Results.Unauthorized();
            var db = http.RequestServices.GetRequiredService<IMongoDatabase>();
            var m = db.GetCollection<Member>("members").Find(x => x.Id == id && x.Active).FirstOrDefault();
            if (m is null || (auth.Principal?.FindFirstValue("tv") ?? "0") != m.TokenVersion.ToString()) return Results.Unauthorized(); // revoked session
            var sub = MemberCore.Current(db, m.Id, PriceEndpoints.Today());
            if (premium && sub is null) return Results.Json(new { error = "subscription_required" }, statusCode: 403);
            http.Items[MemberCore.Key] = (m, sub);
            return await next(ctx);
        });
    public static (Member Member, Subscription? Sub) Who(this HttpContext c) => ((Member, Subscription?))c.Items[MemberCore.Key]!;
}
