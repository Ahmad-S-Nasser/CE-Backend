using CE.Api.Admin;
using CE.Api.Domain;
using MongoDB.Driver;

namespace CE.Api.Members;

/// <summary>Evaluates active alerts of members with a live subscription every few minutes. Fires at most once per price date.
/// Always creates an in-app notification; email/WhatsApp delivery is recorded as undelivered until a provider is connected.</summary>
public class AlertWorker(IMongoDatabase db, ILogger<AlertWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromSeconds(20), ct);
        while (!ct.IsCancellationRequested)
        {
            try { Run(db); } catch (Exception e) { log.LogError(e, "alert evaluation failed"); }
            await Task.Delay(TimeSpan.FromMinutes(5), ct);
        }
    }

    public static int Run(IMongoDatabase db)
    {
        var today = PriceEndpoints.Today(); var fired = 0;
        var alerts = db.GetCollection<PriceAlert>("alerts").Find(a => a.Active).ToList();
        var live = alerts.Select(a => a.MemberId).Distinct().Where(id => MemberCore.Current(db, id, today) is not null
            && db.GetCollection<Member>("members").Find(m => m.Id == id && m.Active).Any()).ToHashSet();
        var names = db.GetCollection<Product>("products").Find(_ => true).ToList().ToDictionary(p => p.Id, p => p.Name);
        var govs = db.GetCollection<Governorate>("governorates").Find(_ => true).ToList().ToDictionary(g => g.Id, g => g.Name);
        foreach (var a in alerts.Where(a => live.Contains(a.MemberId)))
        {
            var (now, prev) = MemberCore.LatestTwo(db, a.ProductId, a.GovernorateId, today);
            if (now is null || a.LastFiredFor == now.Date || a.Threshold is null && a.Kind is not "change") continue;
            var diff = prev is null ? (decimal?)null : now.Avg - prev.Avg;
            var hit = a.Kind switch
            {
                "below" => now.Avg < a.Threshold, "above" => now.Avg > a.Threshold,
                "rise" => diff >= a.Threshold && diff > 0, "fall" => -diff >= a.Threshold && diff < 0,
                "change" => diff is { } d && d != 0, _ => false,
            };
            if (!hit) continue;
            var scopeAr = string.Join(" — ", new[] { a.ProductId is null ? null : names.GetValueOrDefault(a.ProductId)?.Ar, a.GovernorateId is null ? null : govs.GetValueOrDefault(a.GovernorateId)?.Ar }.Where(x => x != null));
            var scopeEn = string.Join(" — ", new[] { a.ProductId is null ? null : names.GetValueOrDefault(a.ProductId)?.En, a.GovernorateId is null ? null : govs.GetValueOrDefault(a.GovernorateId)?.En }.Where(x => x != null));
            if (scopeAr.Length == 0) { scopeAr = "كل الأسعار"; scopeEn = "All prices"; }
            db.GetCollection<Notification>("notifications").InsertOne(new Notification
            {
                Id = Guid.NewGuid().ToString("N"), MemberId = a.MemberId, AlertId = a.Id, CreatedAt = DateTime.UtcNow, Channel = a.Channel, Delivered = a.Channel == "app",
                Text = new($"{scopeAr}: متوسط السعر {now.Avg:N0} جنيه" + (diff is { } d1 ? $" (التغير {d1:+#,0;-#,0;0})" : ""), $"{scopeEn}: average price {now.Avg:N0} EGP" + (diff is { } d2 ? $" (change {d2:+#,0;-#,0;0})" : "")),
            });
            db.GetCollection<PriceAlert>("alerts").UpdateOne(x => x.Id == a.Id, Builders<PriceAlert>.Update.Set(x => x.LastFiredAt, DateTime.UtcNow).Set(x => x.LastFiredFor, now.Date));
            fired++;
        }
        return fired;
    }
}
