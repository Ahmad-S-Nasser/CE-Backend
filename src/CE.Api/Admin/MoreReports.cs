using ClosedXML.Excel;
using CE.Api.Domain;
using MongoDB.Driver;
using static CE.Api.Admin.ReportEndpoints;

namespace CE.Api.Admin;

/// <summary>Analytical Excel reports (view-only, permission "reports"): biggest movers, data coverage / stale prices, producer and governorate comparison.
/// Like every report they include stopped items for the days they were active (tagged "متوقف").</summary>
public static class MoreReports
{
    static bool Range(string from, string to, out DateOnly f, out DateOnly t)
    {
        t = default;
        return Day(from, out f) && Day(to, out t) && t >= f && t <= PriceEndpoints.Today() && t.DayNumber - f.DayNumber <= 366;
    }

    public static void MapAdminMoreReports(this WebApplication app)
    {
        var g = app.MapGroup("/api/admin/reports");

        // price movement between the first and the last day each price exists inside the range
        g.MapGet("/movers.xlsx", (IMongoDatabase db, string from, string to, string? product, string? governorate) =>
        {
            if (!Range(from, to, out var f, out var t)) return Results.BadRequest(new { error = "bad_range" });
            var rows = Load(db, f, t, product, governorate, null);
            var wb = new XLWorkbook(); var ws = Sheet(wb, "أكبر التغيرات", ["المنتج", "الشركة", "الاسم التجاري", "المدينة", "المنطقة", "تاريخ أول سعر", "متوسط أول سعر", "تاريخ آخر سعر", "متوسط آخر سعر", "التغير", "نسبة التغير %", "الحالة"]);
            var n = 2;
            var list = rows.GroupBy(r => (r.TradeNameId, r.City, r.Area)).Select(x => x.OrderBy(r => r.Date).ToList()).Where(x => x.Count >= 2)
                .Select(x => (First: x[0], Last: x[^1])).OrderByDescending(x => x.First.Avg == 0 ? 0 : Math.Abs((double)(x.Last.Avg - x.First.Avg) / (double)x.First.Avg)).ToList();
            foreach (var (a, b) in list)
            {
                Text(ws.Cell(n, 1), a.Product); Text(ws.Cell(n, 2), a.Company); Text(ws.Cell(n, 3), a.Name); Text(ws.Cell(n, 4), a.City); Text(ws.Cell(n, 5), a.Area);
                ws.Cell(n, 6).Value = a.Date.ToDateTime(TimeOnly.MinValue); ws.Cell(n, 6).Style.DateFormat.Format = "yyyy-mm-dd"; ws.Cell(n, 7).Value = a.Avg;
                ws.Cell(n, 8).Value = b.Date.ToDateTime(TimeOnly.MinValue); ws.Cell(n, 8).Style.DateFormat.Format = "yyyy-mm-dd"; ws.Cell(n, 9).Value = b.Avg;
                ws.Cell(n, 10).Value = b.Avg - a.Avg; ws.Cell(n, 11).Value = a.Avg == 0 ? 0 : Math.Round((double)(b.Avg - a.Avg) / (double)a.Avg * 100, 2);
                Text(ws.Cell(n, 12), b.Stopped ? "متوقف" : "نشط"); n++;
            }
            ws.Columns().AdjustToContents();
            return Book(wb, $"price-movers-{f:yyyy-MM-dd}_{t:yyyy-MM-dd}.xlsx");
        }).Need("reports");

        // data health: how many prices each day, and which active names have not been priced recently
        g.MapGet("/coverage.xlsx", (IMongoDatabase db, string from, string to) =>
        {
            if (!Range(from, to, out var f, out var t)) return Results.BadRequest(new { error = "bad_range" });
            var rows = Load(db, f, t, null, null, null);
            var wb = new XLWorkbook();
            var days = Sheet(wb, "التغطية اليومية", ["التاريخ", "عدد الأسعار", "عدد الأسماء التجارية", "عدد المحافظات"]);
            var n = 2;
            for (var d = f; d <= t; d = d.AddDays(1))
            {
                var x = rows.Where(r => r.Date == d).ToList();
                days.Cell(n, 1).Value = d.ToDateTime(TimeOnly.MinValue); days.Cell(n, 1).Style.DateFormat.Format = "yyyy-mm-dd";
                days.Cell(n, 2).Value = x.Count; days.Cell(n, 3).Value = x.Select(r => r.TradeNameId).Distinct().Count(); days.Cell(n, 4).Value = x.Select(r => r.City).Distinct().Count();
                if (x.Count == 0) days.Row(n).Style.Fill.BackgroundColor = XLColor.FromHtml("#FBE4E1");
                n++;
            }
            days.Columns().AdjustToContents();

            var stale = Sheet(wb, "أسماء بلا تحديث", ["المنتج", "الشركة", "الاسم التجاري", "آخر تاريخ سعر", "أيام منذ آخر سعر", "أيام لها سعر داخل النطاق"]);
            var today = PriceEndpoints.Today();
            var all = Load(db, new DateOnly(2000, 1, 1), today, null, null, null).GroupBy(r => r.TradeNameId).ToDictionary(x => x.Key, x => x.ToList());
            var tns = db.GetCollection<TradeName>("tradeNames").Find(x => x.Active).ToList();
            var prods = db.GetCollection<Product>("products").Find(_ => true).ToList().ToDictionary(x => x.Id, x => x.Name.Ar);
            var prc = db.GetCollection<Producer>("producers").Find(_ => true).ToList().ToDictionary(x => x.Id, x => x.Name.Ar);
            n = 2;
            foreach (var tn in tns.Select(tn => (tn, last: all.TryGetValue(tn.Id, out var l) ? l.Max(r => r.Date) : (DateOnly?)null)).OrderBy(x => x.last ?? DateOnly.MinValue))
            {
                Text(stale.Cell(n, 1), prods.GetValueOrDefault(tn.tn.ProductId) ?? ""); Text(stale.Cell(n, 2), prc.GetValueOrDefault(tn.tn.ProducerId) ?? ""); Text(stale.Cell(n, 3), tn.tn.Name.Ar);
                if (tn.last is { } ld) { stale.Cell(n, 4).Value = ld.ToDateTime(TimeOnly.MinValue); stale.Cell(n, 4).Style.DateFormat.Format = "yyyy-mm-dd"; stale.Cell(n, 5).Value = today.DayNumber - ld.DayNumber; }
                else Text(stale.Cell(n, 4), "لا يوجد سعر");
                stale.Cell(n, 6).Value = all.TryGetValue(tn.tn.Id, out var mine) ? mine.Where(r => r.Date >= f && r.Date <= t).Select(r => r.Date).Distinct().Count() : 0;
                n++;
            }
            stale.Columns().AdjustToContents();
            return Book(wb, $"data-coverage-{f:yyyy-MM-dd}_{t:yyyy-MM-dd}.xlsx");
        }).Need("reports");

        // comparison of producers and of governorates over a range (averages of the daily mid price)
        g.MapGet("/comparison.xlsx", (IMongoDatabase db, string from, string to, string? product) =>
        {
            if (!Range(from, to, out var f, out var t)) return Results.BadRequest(new { error = "bad_range" });
            var rows = Load(db, f, t, product, null, null);
            var wb = new XLWorkbook();
            void Block(string title, string first, Func<ReportEndpoints.Row, string> key)
            {
                var ws = Sheet(wb, title, [first, "عدد الأسعار", "أدنى سعر", "أعلى سعر", "متوسط المتوسطات", "الانحراف المعياري"]);
                var n = 2;
                foreach (var x in rows.GroupBy(key).OrderBy(x => x.Average(r => (double)r.Avg)))
                {
                    var mids = x.Select(r => (double)r.Avg).ToList(); var mean = mids.Average();
                    Text(ws.Cell(n, 1), x.Key); ws.Cell(n, 2).Value = mids.Count; ws.Cell(n, 3).Value = x.Min(r => r.Low); ws.Cell(n, 4).Value = x.Max(r => r.High);
                    ws.Cell(n, 5).Value = Math.Round(mean, 0); ws.Cell(n, 6).Value = Math.Round(Math.Sqrt(mids.Sum(v => (v - mean) * (v - mean)) / mids.Count), 1); n++;
                }
                ws.Columns().AdjustToContents();
            }
            Block("مقارنة الشركات", "الشركة", r => r.Company);
            Block("مقارنة المحافظات", "المحافظة", r => r.City);
            return Book(wb, $"comparison-{f:yyyy-MM-dd}_{t:yyyy-MM-dd}.xlsx");
        }).Need("reports");
    }
}
