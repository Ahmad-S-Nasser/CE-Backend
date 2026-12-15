// Usage: node build-catalog.js "<path to companies and products.xlsx>"
// Writes ../../data/catalog/catalog.json and tools/catalog/raw/* (original logo files) + logos-map.json for convert-logos.ps1.
const E = require("exceljs"), fs = require("fs"), path = require("path");
const OUT = path.join(__dirname, "..", "..", "data", "catalog"), RAW = path.join(__dirname, "raw");
const AR = "٠١٢٣٤٥٦٧٨٩";
const latin = (s) => s.replace(/[٠-٩]/g, (d) => AR.indexOf(d));
const norm = (s) => latin(s).replace(/[\u064B-\u0652\u0640]/g, "").replace(/[أإآ]/g, "ا").replace(/ة/g, "ه").replace(/ى/g, "ي").replace(/ؤ/g, "و").replace(/ئ/g, "ي").replace(/(\d) (\d)/g, "$1.$2").replace(/\s+/g, " ").trim().toLowerCase();
const brandKey = (s) => norm(s).replace(/^(اسمنت|سمنت) /, "").replace(/ ?\*+$/, "").trim();
const val = (c) => { let x = c.value; if (x && typeof x === "object") x = x.richText ? x.richText.map((r) => r.text).join("") : x.result !== undefined ? x.result : x.text ?? ""; return x == null ? "" : String(x).replace(/\s+/g, " ").trim(); };

// ---- curated reference data (names are written by us: the workbook only has Arabic, partly with typos) ----
const PRODUCTS = [
  { id: "p-ord", slug: "ordinary", type: "portland", grade: "CEM I", ar: "أسمنت بورتلاندي عادي", en: "Ordinary Portland cement" },
  { id: "p-poz", slug: "pozzolanic", type: "pozzolanic cement", grade: "CEM II", ar: "أسمنت بورتلاندي بوزولاني", en: "Portland pozzolanic cement" },
  { id: "p-res", slug: "resistant", type: "resistant", grade: "CEM I", ar: "أسمنت بورتلاندي مقاوم للكبريتات", en: "Sulfate-resistant Portland cement" },
  { id: "p-rpz", slug: "resistant-pozzolanic", type: "resistant pozzolanic", grade: "CEM IV", ar: "أسمنت بوزولاني مقاوم", en: "Sulfate-resistant pozzolanic cement" },
  { id: "p-mix", slug: "blended", type: "blended", grade: "", ar: "أسمنت مخلوط", en: "Blended cement" },
  { id: "p-slag", slug: "slag", type: "سلاج", grade: "CEM III", ar: "أسمنت الخبث (سلاج)", en: "Slag cement" },
  { id: "p-white", slug: "white", type: "white", grade: "", ar: "أسمنت أبيض", en: "White cement" },
];
const GOV = [ // sheet name (normalised) -> governorate
  ["القاهره", "cairo", "C", "القاهرة", "Cairo"], ["الجيزه", "giza", "GZ", "الجيزة", "Giza"], ["القليوبيه", "qalyubia", "KB", "القليوبية", "Qalyubia"],
  ["المنوفيه", "menoufia", "MNF", "المنوفية", "Menoufia"], ["الشرقيه", "sharqia", "SHR", "الشرقية", "Sharqia"], ["الغربيه", "gharbia", "GH", "الغربية", "Gharbia"],
  ["الدقهليه", "dakahlia", "DK", "الدقهلية", "Dakahlia"], ["دمياط", "damietta", "DT", "دمياط", "Damietta"], ["بورسعيد", "port-said", "PTS", "بورسعيد", "Port Said"],
  ["الاسماعيليه", "ismailia", "IS", "الإسماعيلية", "Ismailia"], ["السويس", "suez", "SUZ", "السويس", "Suez"], ["البحيره", "beheira", "BH", "البحيرة", "Beheira"],
  ["كفرالشيخ", "kafr-el-sheikh", "KFS", "كفر الشيخ", "Kafr El Sheikh"], ["الاسكندريه", "alexandria", "ALX", "الإسكندرية", "Alexandria"], ["مرسي مطروح", "matrouh", "MT", "مطروح", "Matrouh"],
  ["الفيوم", "fayoum", "FYM", "الفيوم", "Fayoum"], ["بني سويف", "beni-suef", "BNS", "بني سويف", "Beni Suef"], ["المنيا", "minya", "MN", "المنيا", "Minya"],
  ["اسيوط", "assiut", "AST", "أسيوط", "Assiut"], ["سوهاج", "sohag", "SHG", "سوهاج", "Sohag"], ["قنا", "qena", "KN", "قنا", "Qena"], ["الاقصر", "luxor", "LX", "الأقصر", "Luxor"],
  ["اسوان", "aswan", "ASN", "أسوان", "Aswan"], ["البحرالاحمر", "red-sea", "BA", "البحر الأحمر", "Red Sea"], ["الوادي الجديد", "new-valley", "WAD", "الوادي الجديد", "New Valley"],
  ["شمال سيناء", "north-sinai", "SIN", "شمال سيناء", "North Sinai"], ["جنوب سيناء", "south-sinai", "JS", "جنوب سيناء", "South Sinai"],
].map(([sheet, slug, iso, ar, en]) => ({ sheet, id: "g-" + slug, slug, iso, ar, en }));
// "الساحل الشمالي" is a region, not a governorate: it becomes an administrative area of Matrouh.
const AREAS = [{ sheet: "الساحل الشمالي", id: "a-north-coast", governorateId: "g-matrouh", ar: "الساحل الشمالي", en: "North Coast" }];

// serial in the workbook (or key for companies that only appear in the governorate sheets) -> clean names + aliases used in the governorate sheets
const CO = {
  1: ["amreyah", "شركة العامرية", "Amreyah Cement", ["اسمنت العامريه انترسمنت", "العامريه"]],
  2: ["titan-alexandria", "شركة تيتان الإسكندرية (المكس)", "Titan Alexandria (El Max)", ["شركه تيتان اسكندريه -المكس"]],
  3: ["titan-beni-suef", "شركة تيتان بني سويف", "Titan Beni Suef", ["شركه تيتان بني سويف"]],
  4: ["asec-minya", "مجموعة مصر أسيك – المنيا", "ASEC Misr Group – Minya", ["شركه مجموعه مصر للاسمنت المنيا"]],
  5: ["asec-qena", "مجموعة مصر أسيك – قنا", "ASEC Misr Group – Qena", ["شركه مجموعه مصر للاسمنت قنا"]],
  6: ["arabian", "الشركة العربية للأسمنت", "Arabian Cement Company", ["الشركه العربيه للاسمنت"]],
  7: ["national-beni-suef", "الشركة الوطنية للأسمنت – بني سويف", "National Cement Company – Beni Suef", ["الشركه الوطنيه للاسمنت ببني سويف"]],
  8: ["arish", "شركة أسمنت العريش", "Arish Cement", ["العريش للاسمنت"]],
  9: ["sinai", "شركة أسمنت سيناء", "Sinai Cement", ["اسمنت سيناء", "شركه سيناء"]],
  10: ["tamir", "شركة التعمير (صناعات مواد البناء)", "Al Tamir (Building Materials Industries)", ["شركه صناعات مواد البناء"]],
  11: ["assiut", "شركة أسيوط سيمكس", "Assiut Cemex", ["اسمنت اسيوط", "سمنت اسيوط"]],
  12: ["heidelberg", "هايدلبرج ماتيريالز (حلوان – السويس – طرة – القطامية)", "Heidelberg Materials (Helwan – Suez – Tura – Qattamiya)", ["هايدلبرج ماتيريالز"]],
  13: ["holcim", "هولسيم", "Holcim", ["هولسيم"]],
  14: ["sewedy", "السويدي للأسمنت", "El Sewedy Cement", ["السويدي"]],
  15: ["misr-beni-suef", "مصر بني سويف", "Misr Beni Suef Cement", ["مصر بني سويف"]],
  16: ["masreen", "المصريين", "Al Masreen Cement", ["المصريين"]],
  17: ["medcom-aswan", "ميدكوم أسوان", "Medcom Aswan", ["اسمنت ميدكوم اسوان"]],
  18: ["nahda", "شركة النهضة للصناعات", "Al Nahda Industries", ["اسمنت النهضه"]],
  19: ["wadi-el-nile", "شركة وادي النيل", "Wadi El Nile Cement", ["اسمنت وادي النيل"]],
  20: ["south-valley", "جنوب الوادي", "South Valley Cement", ["جنوب الوادي"]],
  21: ["shoura", "الشورى للأسمنت", "Al Shoura Cement", ["اسمنت شوري"]],
  sinaiwhite: ["sinai-white", "سيناء للأسمنت الأبيض", "Sinai White Cement", ["سيناء للاسمنت الابيض"], "/assets/logos/p_sinaiwhite.jpg"],
  royal: ["royal-minya", "رويال المنيا للأسمنت الأبيض", "Royal Minya White Cement", ["رويال المنيا للاسمنت الابيض"], "/assets/logos/p_royal.jpg"],
  cleo: ["cleopatra", "كليوباترا", "Cleopatra Cement", ["اسمنت كليوباتر ا", "كليوباترا", "اسمنت كليوباترا"], "/assets/logos/p_cleopatra.jpg"],
};
const aliasMap = new Map(); for (const [k, v] of Object.entries(CO)) for (const a of v[3]) aliasMap.set(norm(a), k);

// ---- English for brand names: word dictionary, written by us (review in admin) ----
const PHRASES = [["وادي النيل", "Wadi El Nile"], ["جنوب الوادي", "South Valley"], ["بني سويف", "Beni Suef"], ["السد العالي", "High Dam"], ["ابو سمبل", "Abu Simbel"], ["اهل مصر", "Ahl Masr"], ["ايه وان", "A One"], ["قاهر البحار", "Qaher Al Bihar"], ["نسر الصعيد", "Nesr El Saeed"]];
const WORDS = { اسيوط: "Assiut", اعمار: "Emaar", اسكندريه: "Alexandria", اسوان: "Aswan", الاسيوطي: "Al Assiuty", الاصلي: "Al Asly", الاقصر: "Luxor", الاساس: "Al Asas", البرج: "Al Borg", التعمير: "Al Tamir", الدلتا: "Delta", السهم: "Al Sahm", السوهاجي: "Al Sohagy", السويدي: "El Sewedy", السويس: "Suez", الشوري: "Al Shoura", الصخره: "Al Sakhra", الصرح: "Al Sarh", الصعيد: "El Saeed", العاده: "Al Adda", العالي: "Al Aali", العامريه: "Al Amreyah", العسكري: "Al Askary", العمران: "Al Omran", الفهد: "Al Fahd", الفيروز: "Al Fayrouz", الفيوم: "Fayoum", الكينج: "The King", الماكس: "Al Max", المخصوص: "Al Makhsous", المسلح: "Al Mosalah", المسله: "Al Masalla", المصري: "Al Masry", المصريين: "Al Masreen", المعلم: "Al Moallem", المقاوم: "Resistant", الممتاز: "Al Momtaz", المنيا: "Minya", المهندس: "Al Mohandes", النخيل: "Al Nakhil", النصر: "Al Nasr", النهضه: "Al Nahda", بلس: "Plus", تشطيبات: "Finishing", تعمير: "Tamir", تيتان: "Titan", حلوان: "Helwan", حورس: "Horus", رويال: "Royal", سلاج: "Slag", سوبر: "Super", سيناء: "Sinai", شطبنا: "Shatabna", شوري: "Shoura", صقر: "Saqr", طره: "Tura", قنا: "Qena", لوكس: "Lux", مصر: "Misr", مقاوم: "Resistant", واحه: "Waha", a1: "A1" };
function english(ar) {
  if (/^a ?1$/i.test(ar.trim())) return "A1";
  let s = norm(ar).replace(/ ?\*+$/, ""); const startsCement = /^(اسمنت|سمنت) /.test(s); s = s.replace(/^(اسمنت|سمنت) /, "");
  const nums = (s.match(/\d+(\.\d+)?/g) || []).join(" "); s = s.replace(/\d+(\.\d+)?/g, " ").replace(/\s+/g, " ").trim();
  for (const [a, e] of PHRASES) s = s.replace(norm(a), "\u0001" + e.replace(/ /g, "\u0002") + "\u0001");
  let words = s.split(" ").filter(Boolean).map((w) => (w.includes("\u0001") ? w.replace(/\u0001/g, "").replace(/\u0002/g, " ") : WORDS[w] ?? w));
  if (words[0] === "Finishing" && words.length > 1) words = [...words.slice(1), "Finishing"]; // "تشطيبات X" -> "X Finishing"
  const wordsJ = words.join(" ").replace(/Al Mosalah Resistant/, "Al Mosalah Resistant");
  return [wordsJ, startsCement ? "Cement" : "", nums].filter(Boolean).join(" ").replace(/\s+/g, " ").trim();
}
// word-level view of a brand: words without "ال", numbers, and the flags that must agree (resistant / finishing)
function words(ar, type) {
  const n = norm(ar).replace(/ ?\*+$/, "").replace("ايه وان", "a1"); const nums = n.match(/\d+(\.\d+)?/g) || [];
  const w = n.replace(/\d+(\.\d+)?/g, " ").split(" ").filter(Boolean).map((x) => x.replace(/^ال/, "")).filter((x) => x && x !== "اسمنت" && x !== "سمنت");
  const res = w.includes("مقاوم") || /resistant/.test(type || ""); const fin = w.includes("تشطيبات") || type === "blended";
  return { set: new Set(w.filter((x) => x !== "مقاوم" && x !== "تشطيبات")), nums, res, fin };
}
// find the existing trade name of this producer that a governorate-sheet brand refers to (same words, compatible numbers/flags), else null
function findExisting(list, producerId, ar, type) {
  const g = words(ar, type); if (!g.set.size) return null;
  const cands = list.filter((t) => t.producerId === producerId).map((t) => ({ t, w: words(t.ar, PRODUCTS.find((p) => p.id === t.productId).type) }))
    .filter(({ w }) => [...g.set].every((x) => w.set.has(x)) && w.res === g.res && (w.fin === g.fin) && (!g.nums.length || !w.nums.length || g.nums.join() === w.nums.join()));
  if (!cands.length) return null;
  const same = cands.filter(({ t }) => PRODUCTS.find((p) => p.id === t.productId).type === type); const pool = same.length ? same : cands;
  pool.sort((a, b) => (a.w.set.size - g.set.size) - (b.w.set.size - g.set.size)); // fewest extra words first
  if (pool.length > 1 && pool[0].w.set.size === pool[1].w.set.size && pool[0].w.nums.join() === pool[1].w.nums.join()) return null; // ambiguous: keep separate
  return pool[0].t;
}
// the workbook is typed without hamza/ta-marbuta; fix the common words for display (admins can still edit every name)
const FIX = { النهضه: "النهضة", الصخره: "الصخرة", المسله: "المسلة", العامريه: "العامرية", اسكندريه: "الإسكندرية", واحه: "واحة", اسيوط: "أسيوط", اسوان: "أسوان", الاقصر: "الأقصر", الاساس: "الأساس", الاسيوطي: "الأسيوطي", الاسيوطى: "الأسيوطي", الاصلي: "الأصلي", السويدى: "السويدي", العسكرى: "العسكري", الوادى: "الوادي", بنى: "بني", المصرى: "المصري", السوهاجى: "السوهاجي", طره: "طرة", العاده: "العادة", اعمار: "إعمار", ايه: "آيه" };
const fixWords = (s) => s.split(" ").map((w) => FIX[w] ?? w).join(" ");
const cleanAr = (s) => fixWords(latin(s)).replace(/\s*\*+$/, "").replace(/^اسمنت /, "أسمنت ").replace(/^سمنت /, "أسمنت ").replace(/(\d) (\d)/g, "$1.$2").replace(/\s+/g, " ").trim();

(async () => {
  const file = process.argv[2]; if (!file) throw new Error("usage: node build-catalog.js <xlsx>");
  const wb = new E.Workbook(); await wb.xlsx.readFile(file);
  const w0 = wb.worksheets[0];

  // 1) companies and their products (sheet 1): serial | company | (brand, type, grade) x n
  const comps = [];
  for (let r = 6; r <= w0.rowCount; r++) {
    const serial = val(w0.getCell(r, 3)), name = val(w0.getCell(r, 4)); if (!serial || !name) continue;
    const prods = []; for (let c = 5; c <= w0.columnCount; c += 3) { const b = val(w0.getCell(r, c)); if (b) prods.push({ brand: b, type: val(w0.getCell(r, c + 1)), grade: val(w0.getCell(r, c + 2)) }); }
    comps.push({ row: r, serial: String(Number(serial)), name, prods });
  }
  // 2) logos: anchored pictures; one picture may cover several rows (Titan serves both Titan companies)
  fs.mkdirSync(RAW, { recursive: true });
  const pics = w0.getImages().map((i) => { const m = wb.model.media[i.imageId]; const f = `img${i.imageId}.${m.extension}`; fs.writeFileSync(path.join(RAW, f), m.buffer); return { file: f, top: i.range.tl.nativeRow + 1, bottom: (i.range.br ? i.range.br.nativeRow : i.range.tl.nativeRow) + 1 }; });
  const logoFor = (row) => pics.find((p) => row >= p.top && row <= p.bottom)?.file;

  const products = PRODUCTS.map(({ id, slug, ar, en }) => ({ id, slug, ar, en }));
  const productOf = (type) => PRODUCTS.find((p) => p.type === type) ?? (() => { throw new Error("unknown type " + type); })();
  const producers = [], tradeNames = [], logosMap = [];
  const mkProducer = (key, row) => {
    const [slug, ar, en, , fallbackLogo] = CO[key]; const id = "c-" + slug;
    const raw = row ? logoFor(row) : undefined;
    if (raw) logosMap.push({ raw, out: `${id}.png` });
    producers.push({ id, key: String(key), slug, ar, en, logo: raw ? `${id}.png` : fallbackLogo ?? null, order: producers.length });
    return id;
  };
  const pidOf = {}; for (const c of comps) { if (!CO[c.serial]) throw new Error("no curated name for serial " + c.serial + " " + c.name); pidOf[c.serial] = mkProducer(c.serial, c.row); }
  for (const k of ["sinaiwhite", "royal", "cleo"]) pidOf[k] = mkProducer(k, null);
  const addBrand = (key, ar, type, grade) => {
    const pr = productOf(type); const producerId = pidOf[key]; const k = brandKey(ar);
    let t = tradeNames.find((x) => x.producerId === producerId && x._k === k && x.productId === pr.id);
    if (t) return t;
    const strength = (ar.match(/(?:^|\D)(22|32|42|52)[. ]?5/) || [])[1];
    t = { id: `t-${producerId.slice(2)}-${tradeNames.filter((x) => x.producerId === producerId).length + 1}`, producerId, productId: pr.id, ar: cleanAr(ar), en: english(ar), grade: grade ? grade.replace(/CEM (\d)/, (_, d) => "CEM " + ["", "I", "II", "III", "IV"][d]) : pr.grade, strength: strength ? Number(strength + ".5") : null, _k: k };
    tradeNames.push(t); return t;
  };
  for (const c of comps) for (const p of c.prods) addBrand(c.serial, p.brand, p.type, p.grade);

  // 3) governorate sheets: which brand is sold where
  const govBySheet = new Map(GOV.map((g) => [norm(g.sheet), g])); const areaBySheet = new Map(AREAS.map((a) => [norm(a.sheet), a]));
  const avail = new Set(), problems = [];
  for (const w of wb.worksheets.slice(1)) {
    const sn = norm(w.name); const area = areaBySheet.get(sn); const gov = area ? GOV.find((g) => g.id === area.governorateId) : govBySheet.get(sn);
    if (!gov) { problems.push("unknown sheet " + w.name); continue; }
    let h = 0, cols = {}; for (let r = 1; r <= 6 && !h; r++) { const hdr = {}; for (let c = 1; c <= w.columnCount; c++) { const x = val(w.getCell(r, c)); if (x) hdr[x.toLowerCase()] = c; } if (hdr.brand) { h = r; cols = hdr; } }
    for (let r = h + 1; h && r <= w.rowCount; r++) {
      const brand = val(w.getCell(r, cols.brand)); if (!brand) continue;
      const key = aliasMap.get(norm(val(w.getCell(r, cols.producer)))); if (!key) { problems.push(`${w.name} r${r}: producer "${val(w.getCell(r, cols.producer))}" unknown`); continue; }
      const type = val(w.getCell(r, cols["cement type"])) || "";
      const pid = pidOf[key], k = brandKey(brand);
      let t = tradeNames.find((x) => x.producerId === pid && x._k === k && PRODUCTS.find((p) => p.id === x.productId).type === type) ?? findExisting(tradeNames, pid, brand, type);
      if (!t) t = addBrand(key, brand, type, "");
      avail.add(`${t.id}|${gov.id}|${area?.id ?? ""}`);
    }
  }
  const catalog = {
    generatedFrom: path.basename(file), categories: [{ id: "cement", slug: "cement", ar: "أسمنت", en: "Cement" }], products,
    governorates: GOV.map(({ id, slug, iso, ar, en }) => ({ id, slug, iso: "EG-" + iso, ar, en })), areas: AREAS.map(({ id, governorateId, ar, en }) => ({ id, governorateId, ar, en })),
    producers, tradeNames: tradeNames.map(({ _k, ...t }) => t),
    availability: [...avail].map((s) => { const [tradeNameId, governorateId, areaId] = s.split("|"); return { tradeNameId, governorateId, areaId: areaId || null }; }),
  };
  fs.mkdirSync(OUT, { recursive: true });
  fs.writeFileSync(path.join(OUT, "catalog.json"), JSON.stringify(catalog, null, 1));
  fs.writeFileSync(path.join(__dirname, "logos-map.json"), JSON.stringify(logosMap, null, 1));
  console.log(`producers ${producers.length} (logos from workbook: ${logosMap.length}), trade names ${tradeNames.length}, availability ${catalog.availability.length}`);
  if (problems.length) console.log("PROBLEMS:\n " + problems.join("\n "));
})();
