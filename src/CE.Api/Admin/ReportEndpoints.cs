using ClosedXML.Excel;
using CE.Api.Domain;
using MongoDB.Driver;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace CE.Api.Admin;

/// <summary>Reports (view-only): daily PDF, daily Excel, date-range Excel, monthly-average Excel.
/// Stopped trade names/products are NOT filtered out: their active days stay in reports, tagged "متوقف" (ADMIN-SPEC §4).</summary>
public static class ReportEndpoints
{
    const string Xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    record Row(DateOnly Date, string Name, string Company, string Product, string City, string Area, decimal Low, decimal High, DateTime UpdatedAt, bool Stopped)
    { public decimal Avg => Math.Round((Low + High) / 2, 0); }

    static bool Day(string? s, out DateOnly d) => DateOnly.TryParseExact(s, "yyyy-MM-dd", out d);

    static List<Row> Load(IMongoDatabase db, DateOnly from, DateOnly to, string? product, string? governorate, string? producer)
    {
        var tns = db.GetCollection<TradeName>("tradeNames").Find(_ => true).ToList().ToDictionary(x => x.Id);
        var prods = db.GetCollection<Product>("products").Find(_ => true).ToList().ToDictionary(x => x.Id);
        var prc = db.GetCollection<Producer>("producers").Find(_ => true).ToList().ToDictionary(x => x.Id);
        var gov = db.GetCollection<Governorate>("governorates").Find(_ => true).ToList().ToDictionary(x => x.Id);
        var areas = db.GetCollection<Area>("areas").Find(_ => true).ToList().ToDictionary(x => x.Id);
        return db.GetCollection<PriceEntry>("prices").Find(x => !x.Deleted).ToList()
            .Where(p => p.Date >= from && p.Date <= to && tns.ContainsKey(p.TradeNameId))
            .Select(p => (p, t: tns[p.TradeNameId]))
            .Where(x => (string.IsNullOrEmpty(product) || x.t.ProductId == product) && (string.IsNullOrEmpty(governorate) || x.p.GovernorateId == governorate) && (string.IsNullOrEmpty(producer) || x.t.ProducerId == producer))
            .Select(x =>
            {
                var pr = prods.GetValueOrDefault(x.t.ProductId);
                return new Row(x.p.Date, x.t.Name.Ar, prc.GetValueOrDefault(x.t.ProducerId)?.Name.Ar ?? "", pr?.Name.Ar ?? "",
                    gov.GetValueOrDefault(x.p.GovernorateId)?.Name.Ar ?? "", x.p.AreaId is null ? "" : areas.GetValueOrDefault(x.p.AreaId)?.Name.Ar ?? "",
                    x.p.Low, x.p.High, x.p.UpdatedAt, !x.t.Active || pr is { Active: false });
            })
            .OrderBy(r => r.Date).ThenBy(r => r.Product).ThenBy(r => r.Company).ThenBy(r => r.Name).ThenBy(r => r.City).ThenBy(r => r.Area).ToList();
    }

    static IResult Book(XLWorkbook wb, string file)
    {
        var ms = new MemoryStream(); wb.SaveAs(ms); ms.Position = 0;
        return Results.File(ms, Xlsx, file);
    }
    /// <summary>Cells starting with = + - @ are written as text so a trade name can never run as a formula.</summary>
    static void Text(IXLCell c, string v) { c.Value = v; c.Style.NumberFormat.Format = "@"; }

    static IXLWorksheet Sheet(XLWorkbook wb, string title, string[] heads)
    {
        var ws = wb.AddWorksheet(title); ws.RightToLeft = true;
        for (var i = 0; i < heads.Length; i++) { var c = ws.Cell(1, i + 1); c.Value = heads[i]; c.Style.Font.Bold = true; c.Style.Fill.BackgroundColor = XLColor.FromHtml("#E5FBFF"); }
        ws.SheetView.FreezeRows(1);
        return ws;
    }

    public static void MapAdminReports(this WebApplication app)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var font = Path.Combine(AppContext.BaseDirectory, "Fonts", "Alexandria.ttf"); // OFL; system fonts are disabled in QuestPDF, so the report font ships with the app
        if (File.Exists(font)) { using var fs = File.OpenRead(font); QuestPDF.Drawing.FontManager.RegisterFont(fs); } // free below the revenue threshold; review before production (README)
        var g = app.MapGroup("/api/admin/reports");

        g.MapGet("/daily.xlsx", (IMongoDatabase db, string date, string? product, string? governorate, string? producer) =>
        {
            if (!Day(date, out var d) || d > PriceEndpoints.Today()) return Results.BadRequest(new { error = "bad_date" });
            var rows = Load(db, d, d, product, governorate, producer);
            var wb = new XLWorkbook(); var ws = Sheet(wb, "الأسعار اليومية", ["المنتج", "الشركة", "الاسم التجاري", "المدينة", "المنطقة", "الحد الأدنى", "الحد الأعلى", "المتوسط", "آخر تحديث", "الحالة"]);
            for (var i = 0; i < rows.Count; i++)
            {
                var r = rows[i]; var n = i + 2;
                Text(ws.Cell(n, 1), r.Product); Text(ws.Cell(n, 2), r.Company); Text(ws.Cell(n, 3), r.Name); Text(ws.Cell(n, 4), r.City); Text(ws.Cell(n, 5), r.Area);
                ws.Cell(n, 6).Value = r.Low; ws.Cell(n, 7).Value = r.High; ws.Cell(n, 8).Value = r.Avg; ws.Cell(n, 9).Value = r.UpdatedAt; ws.Cell(n, 9).Style.DateFormat.Format = "yyyy-mm-dd hh:mm";
                Text(ws.Cell(n, 10), r.Stopped ? "متوقف" : "نشط");
            }
            ws.Columns().AdjustToContents();
            return Book(wb, $"daily-prices-{d:yyyy-MM-dd}.xlsx");
        }).Need("reports");

        g.MapGet("/range.xlsx", (IMongoDatabase db, string from, string to, string? product, string? governorate) =>
        {
            if (!Day(from, out var f) || !Day(to, out var t) || t < f || t > PriceEndpoints.Today() || t.DayNumber - f.DayNumber > 366) return Results.BadRequest(new { error = "bad_range" });
            var rows = Load(db, f, t, product, governorate, null);
            var wb = new XLWorkbook(); var ws = Sheet(wb, "نطاق الأسعار", ["التاريخ", "المنتج", "الشركة", "الاسم التجاري", "المدينة", "المنطقة", "الحد الأدنى", "الحد الأعلى", "المتوسط", "الحالة"]);
            for (var i = 0; i < rows.Count; i++)
            {
                var r = rows[i]; var n = i + 2;
                ws.Cell(n, 1).Value = r.Date.ToDateTime(TimeOnly.MinValue); ws.Cell(n, 1).Style.DateFormat.Format = "yyyy-mm-dd";
                Text(ws.Cell(n, 2), r.Product); Text(ws.Cell(n, 3), r.Company); Text(ws.Cell(n, 4), r.Name); Text(ws.Cell(n, 5), r.City); Text(ws.Cell(n, 6), r.Area);
                ws.Cell(n, 7).Value = r.Low; ws.Cell(n, 8).Value = r.High; ws.Cell(n, 9).Value = r.Avg; Text(ws.Cell(n, 10), r.Stopped ? "متوقف" : "نشط");
            }
            ws.Columns().AdjustToContents();
            return Book(wb, $"price-range-{f:yyyy-MM-dd}_{t:yyyy-MM-dd}.xlsx");
        }).Need("reports");

        g.MapGet("/average.xlsx", (IMongoDatabase db, int year, string? product, int? month) =>
        {
            if (year < 2000 || year > PriceEndpoints.Today().Year || month is < 1 or > 12) return Results.BadRequest(new { error = "bad_date" });
            var rows = Load(db, new DateOnly(year, 1, 1), new DateOnly(year, 12, 31), product, null, null);
            var months = month is { } m ? [m] : Enumerable.Range(1, 12).ToArray();
            var heads = new List<string> { "المنتج", "الشركة", "الاسم التجاري", "المدينة", "المنطقة" }; heads.AddRange(months.Select(x => $"{year}-{x:00}"));
            var wb = new XLWorkbook(); var ws = Sheet(wb, "متوسط الأسعار", [.. heads]);
            var n = 2;
            foreach (var grp in rows.GroupBy(r => (r.Product, r.Company, r.Name, r.City, r.Area)).OrderBy(x => x.Key.Product).ThenBy(x => x.Key.Company).ThenBy(x => x.Key.Name))
            {
                Text(ws.Cell(n, 1), grp.Key.Product); Text(ws.Cell(n, 2), grp.Key.Company); Text(ws.Cell(n, 3), grp.Key.Name); Text(ws.Cell(n, 4), grp.Key.City); Text(ws.Cell(n, 5), grp.Key.Area);
                for (var i = 0; i < months.Length; i++)
                {
                    var inM = grp.Where(r => r.Date.Month == months[i]).ToList();
                    if (inM.Count > 0) ws.Cell(n, 6 + i).Value = Math.Round(inM.Average(r => (r.Low + r.High) / 2), 0);
                }
                n++;
            }
            ws.Columns().AdjustToContents();
            return Book(wb, $"average-prices-{year}{(month is { } mm ? $"-{mm:00}" : "")}.xlsx");
        }).Need("reports");

        g.MapGet("/daily.pdf", (IMongoDatabase db, string date, string? product, string? governorate, string? producer) =>
        {
            if (!Day(date, out var d) || d > PriceEndpoints.Today()) return Results.BadRequest(new { error = "bad_date" });
            var rows = Load(db, d, d, product, governorate, producer);
            var pdf = Document.Create(doc => doc.Page(p =>
            {
                p.Size(PageSizes.A4.Landscape()); p.Margin(24); p.ContentFromRightToLeft(); p.DefaultTextStyle(x => x.FontSize(9).FontFamily("Alexandria"));
                p.Header().Column(c => { c.Item().Text("أسمنت مصر — تقرير الأسعار اليومية").FontSize(16).Bold(); c.Item().Text($"التاريخ: {d:yyyy-MM-dd}").FontSize(10); });
                p.Content().PaddingTop(10).Table(t =>
                {
                    t.ColumnsDefinition(c => { c.RelativeColumn(2); c.RelativeColumn(2); c.RelativeColumn(3); c.RelativeColumn(2); c.RelativeColumn(2); c.ConstantColumn(55); c.ConstantColumn(55); c.ConstantColumn(55); });
                    string[] heads = ["المنتج", "الشركة", "الاسم التجاري", "المدينة", "المنطقة", "الأدنى", "الأعلى", "المتوسط"];
                    t.Header(h => { foreach (var x in heads) h.Cell().Background("#E5FBFF").Padding(4).Text(x).Bold(); });
                    foreach (var r in rows)
                    {
                        string[] cells = [r.Product, r.Company, r.Name + (r.Stopped ? " (متوقف)" : ""), r.City, r.Area, r.Low.ToString("0"), r.High.ToString("0"), r.Avg.ToString("0")];
                        foreach (var x in cells) t.Cell().BorderBottom(0.5f).BorderColor("#cccccc").Padding(4).Text(x);
                    }
                });
                p.Footer().AlignCenter().Text(x => { x.Span("صفحة "); x.CurrentPageNumber(); x.Span(" / "); x.TotalPages(); });
            })).GeneratePdf();
            return Results.File(pdf, "application/pdf", $"daily-prices-{d:yyyy-MM-dd}.pdf");
        }).Need("reports");
    }
}
