using CE.Api.Domain;
using MongoDB.Driver;
namespace CE.Api.Data;

/// <summary>Dev seed, run once when the database is empty. Prices/news are placeholders (design samples), replaced by the import from the live site.</summary>
public static class Seed
{
    static IMongoCollection<T> C<T>(IMongoDatabase db, string n) => db.GetCollection<T>(n);
    static string Id() => Guid.NewGuid().ToString("N");

    public static void Run(IMongoDatabase db)
    {
        if (C<Product>(db, "products").CountDocuments(_ => true) == 0)
        {
            C<Category>(db, "categories").InsertMany([new Category { Id = "cement", Slug = "cement", Name = new("أسمنت", "Cement") }]);
            C<Product>(db, "products").InsertMany([
                new Product{Id="p-ord",CategoryId="cement",Slug="ordinary",Name=new("أسمنت بورتلاندى عادي","Ordinary Portland cement")},
                new Product{Id="p-poz",CategoryId="cement",Slug="pozzolanic",Name=new("أسمنت بورتلاندى بوزلانى","Portland pozzolanic cement")},
                new Product{Id="p-res",CategoryId="cement",Slug="resistant",Name=new("أسمنت بورتلاندى مقاوم","Sulfate-resistant cement")},
                new Product{Id="p-mix",CategoryId="cement",Slug="blended",Name=new("أسمنت مخلوط","Blended cement")}]);
            C<Producer>(db, "producers").InsertMany([
                new Producer{Id="c-sv",Slug="south-valley",Name=new("جنوب الوادى","South Valley Cement"),LogoUrl="/assets/logos/s_southvalley.jpg"},
                new Producer{Id="c-nat",Slug="national-beni-suef",Name=new("الوطنية للأسمنت ببني سويف","National Cement"),LogoUrl="/assets/logos/s_national.jpg"},
                new Producer{Id="c-arab",Slug="arabian",Name=new("الشركة العربية للأسمنت","Arabian Cement")},
                new Producer{Id="c-nile",Slug="wadi-el-nile",Name=new("أسمنت وادي النيل","Wadi El Nile Cement")},
                new Producer{Id="c-cemex",Slug="cemex",Name=new("Cemex","Cemex"),LogoUrl="/assets/logos/p_cemex.jpg"},
                new Producer{Id="c-bmic",Slug="bmic",Name=new("صناعات مواد البناء (BMIC)","BMIC"),LogoUrl="/assets/logos/p_bmic.jpg"},
                new Producer{Id="c-cleo",Slug="cleopatra",Name=new("كليوباترا","Cleopatra"),LogoUrl="/assets/logos/p_cleopatra.jpg"},
                new Producer{Id="c-sinai",Slug="sinai-white",Name=new("سيناء للأسمنت الأبيض","Sinai White Cement"),LogoUrl="/assets/logos/p_sinaiwhite.jpg"},
                new Producer{Id="c-royal",Slug="royal-minya",Name=new("رويال المنيا","Royal Minya"),LogoUrl="/assets/logos/p_royal.jpg"}]);
            C<Governorate>(db, "governorates").InsertMany([
                new Governorate{Id="g-cai",Slug="cairo",Name=new("القاهرة","Cairo")},
                new Governorate{Id="g-gza",Slug="giza",Name=new("الجيزة","Giza")},
                new Governorate{Id="g-alx",Slug="alexandria",Name=new("الإسكندرية","Alexandria")}]);
            C<TradeName>(db, "tradeNames").InsertMany([
                new TradeName{Id="t1",ProductId="p-ord",ProducerId="c-sv",Name=new("جنوب الوادى 42.5","South Valley 42.5")},
                new TradeName{Id="t2",ProductId="p-ord",ProducerId="c-nile",Name=new("وادي النيل 42.5","Wadi El Nile 42.5")},
                new TradeName{Id="t3",ProductId="p-poz",ProducerId="c-arab",Name=new("المسلح بلس 42.5","Al-Mosalah Plus 42.5")},
                new TradeName{Id="t4",ProductId="p-ord",ProducerId="c-nat",Name=new("السهم 42.5","Al-Sahm 42.5")}]);
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var stamp = DateTime.UtcNow.Date.AddHours(9).AddMinutes(30);
            var rows = new (string t, string g, decimal lo, decimal hi, decimal prev)[] {
                ("t1","g-cai",3850,3870,3860),("t2","g-cai",3780,3780,3780),("t3","g-cai",3970,3980,3960),("t4","g-cai",3850,3860,3870),
                ("t1","g-gza",3840,3860,3850),("t1","g-alx",3880,3900,3890)};
            var prices = new List<PriceEntry>();
            foreach (var r in rows)
            {
                prices.Add(new PriceEntry{Id=Id(),TradeNameId=r.t,GovernorateId=r.g,Date=today.AddDays(-1),Low=r.prev,High=r.prev,UpdatedAt=stamp.AddDays(-1)});
                prices.Add(new PriceEntry{Id=Id(),TradeNameId=r.t,GovernorateId=r.g,Date=today,Low=r.lo,High=r.hi,UpdatedAt=stamp});
            }
            C<PriceEntry>(db, "prices").InsertMany(prices);
        }

        if (C<Slide>(db, "slides").CountDocuments(_ => true) == 0)
        {
            Localized L(string a, string e) => new(a, e);
            Fact F(string av, string ev, string al, string el) => new(L(av, ev), L(al, el));
            C<Slide>(db, "slides").InsertMany([
                // Slide 1 headline is the live site's wording; owner decides (editable in admin).
                new Slide{Id="s1",Order=0,Kind="board",Image="/assets/hero/hero-1.jpg",Href="/prices",Eyebrow=L("الأسعار","Prices"),Title=L("أسعار *الأسمنت* لحظة بلحظة من مصادرها","Cement *prices* today"),Text=L("أسعار كل الشركات والمحافظات في مكان واحد، تُحدَّث يوميًا وعند كل تغيير.","Every company and governorate in one place, updated daily and on every change."),Cta=L("تصفح الأسعار","Browse prices")},
                new Slide{Id="s2",Order=1,Image="/assets/hero/hero-2.jpg",Href="/plans",Eyebrow=L("التاريخ والمقارنة","History & comparison"),Title=L("تابع حركة *السعر* وقارن بين الشركات","Track price *moves* and compare companies"),Text=L("رسوم بيانية لآخر 12 شهرًا، تصدير Excel، وتنبيهات عند تغيّر السعر.","12-month charts, Excel export and price-change alerts."),Cta=L("اعرف الاشتراكات","See plans"),Facts=[F("12 شهرًا","12 months","من تاريخ الأسعار","of price history"),F("Excel","Excel","تصدير الجداول","table export"),F("تنبيهات","Alerts","عند تغيّر السعر","when a price changes")]},
                new Slide{Id="s3",Order=2,Image="/assets/hero/hero-3.jpg",Href="/quote",Eyebrow=L("المتجر","Store"),Title=L("اطلب *أسمنتك* مباشرة","Order your *cement* directly"),Text=L("عادي وبوزلاني ومقاوم بعبوات الشركة. أرسل طلبك وسنتواصل معك بالسعر.","Ordinary, pozzolanic and resistant. Send a request and we reply with a price."),Cta=L("طلب عرض سعر","Request a quote"),Facts=[F("عادي","Ordinary","أسمنت بورتلاندي","Portland cement"),F("بوزلاني","Pozzolanic","أسمنت بورتلاندي","Portland cement"),F("مقاوم","Resistant","للكبريتات","sulfate resistance")]},
                new Slide{Id="s4",Order=3,Image="/assets/hero/hero-4.jpg",Href="/producers",Eyebrow=L("المنتجون","Producers"),Title=L("تعرّف على *شركات الأسمنت* في مصر","Meet Egypt's *cement companies*"),Text=L("ملف كل شركة: المصانع والأنواع وأسعار اليوم.","Each company's plants, types and today's prices."),Cta=L("تصفح المنتجين","Browse producers"),Facts=[F("رمادي","Grey","ملفات الشركات","company profiles"),F("أبيض","White","ملفات الشركات","company profiles"),F("أسعار اليوم","Today's prices","لكل شركة","per company")]},
                new Slide{Id="s5",Order=4,Image="/assets/hero/hero-5.jpg",Href="/news",Eyebrow=L("الأخبار","News"),Title=L("أخبار *الصناعة* أولًا بأول","Industry *news* as it happens"),Text=L("أخبار السوق المحلي والعالمي والقرارات التي تؤثر على الأسعار.","Local and global market news and decisions that move prices."),Cta=L("اقرأ الأخبار","Read the news"),Facts=[F("أخبار الأسمنت","Cement news","السوق المحلي","local market"),F("أخبار عامة","General","الاقتصاد والبناء","economy & building"),F("حول العالم","Worldwide","أسمنت عالمي","global cement")]}]);
        }

        if (C<NewsCategory>(db, "newsCategories").CountDocuments(_ => true) == 0)
        {
            C<NewsCategory>(db, "newsCategories").InsertMany([
                new NewsCategory{Id="n1",Slug="cement-news",Name=new("أخبار الأسمنت في مصر","Cement news in Egypt")},
                new NewsCategory{Id="n2",Slug="general",Name=new("أخبار عامة","General news")},
                new NewsCategory{Id="n3",Slug="world",Name=new("أخبار الأسمنت حول العالم","Cement news worldwide")}]);
            C<Article>(db, "articles").InsertMany([
                new Article{Id=Id(),Slug="sample-1",CategoryId="n1",Title=new("[عنوان الخبر — يُنقل من أرشيف الموقع الحالي]","[Headline — migrated from the current site archive]"),Body=new("[نص الخبر]","[Article text]"),PublishedAt=DateTime.UtcNow.AddDays(-1)},
                new Article{Id=Id(),Slug="sample-2",CategoryId="n2",Title=new("[عنوان الخبر — يُنقل من أرشيف الموقع الحالي]","[Headline — migrated from the current site archive]"),Body=new("[نص الخبر]","[Article text]"),PublishedAt=DateTime.UtcNow.AddDays(-2)},
                new Article{Id=Id(),Slug="sample-3",CategoryId="n3",Title=new("[عنوان الخبر — يُنقل من أرشيف الموقع الحالي]","[Headline — migrated from the current site archive]"),Body=new("[نص الخبر]","[Article text]"),PublishedAt=DateTime.UtcNow.AddDays(-3)}]);
            C<Ad>(db, "ads").InsertMany(new[]{"amreyah","arabian","misr","mondi","sinai","titan"}.Select(n => new Ad{Id=Id(),Placement="home",Image=$"/assets/sponsors/ad-{n}.jpg",Alt=n}));
            C<Partner>(db, "partners").InsertMany([
                new Partner{Id=Id(),Slug="al-nahda",Name=new("أسمنت النهضة","Al Nahda Cement"),Logo="/assets/logos/s_alnahda.jpg"},
                new Partner{Id=Id(),Slug="arish",Name=new("العريش للأسمنت","Arish Cement"),Logo="/assets/logos/s_arish.jpg"},
                new Partner{Id=Id(),Slug="misr",Name=new("أسمنت المصريين","Al Masreyeen Cement"),Logo="/assets/logos/s_misr.jpg"}]);
            C<Job>(db, "jobs").InsertMany([
                new Job{Id=Id(),Slug="sample-job",Title=new("[مسمى وظيفي — يُنقل من الموقع الحالي]","[Job title — migrated from the current site]"),Description=new("[وصف الوظيفة]","[Job description]"),Location="القاهرة",PostedAt=DateTime.UtcNow.AddDays(-5)}]);
        }

        if (C<SitePage>(db, "pages").CountDocuments(_ => true) == 0)
        {
            const string ph = "[النص الحالي للصفحة يُنقل كما هو من الموقع الحالي.]";
            C<SitePage>(db, "pages").InsertMany([
                new SitePage{Id="about",Slug="about",Title=new("عن أسمنت مصر","About Cement Egypt"),Body=new(ph,"[Current page text, migrated as-is from the current site.]")},
                new SitePage{Id="vision",Slug="vision",Title=new("رؤيتنا","Our vision"),Body=new(ph,"[Current page text, migrated as-is from the current site.]")},
                new SitePage{Id="disclaimer",Slug="disclaimer",Title=new("اخلاء المسئولية","Disclaimer"),Body=new("الأسعار المعروضة استرشادية وتصدر عن مصادرها. "+ph,"Prices shown are indicative and come from their sources. [Current page text.]")}]);
            C<Plan>(db, "plans").InsertMany([
                new Plan{Id="m",Order=0,Name=new("شهري","Monthly"),Days=30},
                new Plan{Id="q",Order=1,Name=new("ربع سنوي","Quarterly"),Days=90},
                new Plan{Id="y",Order=2,Name=new("سنوي","Yearly"),Days=365}]);
        }
    }
}