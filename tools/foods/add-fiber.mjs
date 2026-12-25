// Fills the fiber and satfat columns of the seed's bg-foods.csv for its Open Food Facts products, looked up by
// barcode through the search-a-licious API, 100 at a time, one request a second. Dishes have no source for these,
// so they stay blank (unknown). Values that are negative, fiber over 100 g or saturated fat above fat are dropped.
//   node tools/foods/add-fiber.mjs
import path from "node:path";
import { repo, readCsv, searchOff, writeCsv } from "./lib.mjs";

const file = path.join(repo, "src/Plate.Web/Data/Seed/bg-foods.csv");

const rows = readCsv(file);
const products = rows.filter((r) => r.kind === "product" && r.barcode);
const found = new Map();
for (let i = 0; i < products.length; i += 100) {
    const batch = products.slice(i, i + 100);
    const q = `code:(${batch.map((r) => r.barcode).join(" OR ")})`;
    const json = await searchOff(`q=${encodeURIComponent(q)}&page_size=100&fields=code,nutriments`);
    for (const p of json.hits) {
        found.set(p.code, p.nutriments || {});
    }
    process.stdout.write(`${Math.min(i + 100, products.length)}/${products.length} looked up\r`);
    await new Promise((r) => setTimeout(r, 1000));
}

const num = (v) => (v === undefined || v === null || v === "" || isNaN(+v) ? undefined : +v);
let fiber = 0, satfat = 0;
for (const r of rows) {
    const n = r.kind === "product" ? found.get(r.barcode) : undefined;
    const f = num(n?.fiber_100g);
    const s = num(n?.["saturated-fat_100g"]);
    r.fiber = f !== undefined && f >= 0 && f <= 100 ? f : r.fiber ?? "";
    r.satfat = s !== undefined && s >= 0 && s <= +r.fat + 0.5 ? s : r.satfat ?? "";
    if (r.fiber !== "") fiber++;
    if (r.satfat !== "") satfat++;
}
writeCsv(file, Object.keys(rows[0]), rows);
console.log(`\n${found.size} of ${products.length} products found; fiber on ${fiber}, saturated fat on ${satfat} of ${rows.length} rows`);
