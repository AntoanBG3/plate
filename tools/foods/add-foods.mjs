// Adds collected foods to the seed: rows from Open Food Facts to src/Plate.Web/Data/Seed/bg-foods.csv (committed), and
// every other row, read from a maker's or a chain's own pages, to the private data/bg-dishes.csv (README "Food data").
//
//   node tools/foods/add-foods.mjs [--private <bg-dishes.csv>] [--dry-run] <collected.csv>...
//
// The files have the seed's columns. A row is refused, with the reason, when its values can't be right, its barcode is
// wrong or its food is already there; Open Food Facts rows go first, so a product both have is kept once, from there.
import fs from "node:fs";
import path from "node:path";
import { pathToFileURL } from "node:url";
import { repo, dishesFile, readCsv, writeCsv, validEan } from "./lib.mjs";
import { accept } from "./translate-products.mjs";

const seedDir = path.join(repo, "src/Plate.Web/Data/Seed");
const columns = ["kind", "barcode", "name_bg", "name_en", "brand", "kcal", "protein", "carbs", "fat", "serving_g", "source", "fiber", "satfat", "piece_g", "basis", "category"];
const CATEGORIES = new Set(["Meat", "FishAndSeafood", "DairyAndEggs", "BreadAndGrains", "Legumes", "Vegetables", "Fruit", "NutsAndSeeds", "FatsAndOils", "SweetsAndSnacks", "Drinks", "Dishes", "SaucesAndSpices"]);

export const fromOpenFoodFacts = (row) => row.source.startsWith("https://world.openfoodfacts.org/");

/** Why a row can't be added, or null. Fiber counts 2 kcal a gram; polyols and alcohol explain more, up to 60 kcal. */
export function problem(row) {
    const [kcal, protein, carbs, fat] = [row.kcal, row.protein, row.carbs, row.fat].map((v) => (v === "" ? NaN : +v));
    if (![kcal, protein, carbs, fat].every((v) => Number.isFinite(v) && v >= 0)) return "a value is missing";
    const [fiber, satfat] = [+row.fiber || 0, +row.satfat || 0];
    if (kcal > 900 || protein + carbs + fat > 100.5 || satfat > fat) return "impossible values";
    if (Math.abs(kcal - (4 * protein + 4 * carbs + 9 * fat + 2 * fiber)) > Math.max(60, 0.12 * kcal)) return "energy doesn't fit the macros";
    if (row.kind === "product" ? !validEan(row.barcode) : row.kind !== "generic" || row.barcode) return "wrong kind or barcode";
    if (!row.name_bg || accept(row.name_bg, row.name_en) !== row.name_en) return "no usable English name";
    if (!CATEGORIES.has(row.category)) return "no category";
    if (!/^https?:\/\//.test(row.source)) return "no source";
    return null;
}

/** Open Food Facts often has the whole pack as the serving, and the app would suggest logging all of it. */
export function serving(row) {
    const most = ["Drinks", "Dishes"].includes(row.category) ? 500 : 329;
    return +row.serving_g > 0 && +row.serving_g <= most ? row.serving_g : "";
}

/**
 * An Open Food Facts product's names without a maker at their end: the app shows the brand beside the name, and offers
 * products that share a name as one food. The private rows keep theirs, since they are seeded by name.
 */
export function withoutMaker(row) {
    const fields = row.name_bg.split(",");
    if (!fromOpenFoodFacts(row) || fields.length < 2 || !row.brand || fields.at(-1).trim().toLowerCase() !== row.brand.trim().toLowerCase()) return row;
    const cut = (name) => name.slice(0, name.lastIndexOf(",") < 0 ? undefined : name.lastIndexOf(",")).trim();
    return { ...row, name_bg: cut(row.name_bg), name_en: cut(row.name_en) };
}

/** The rows of `collected` to add to each file, and those refused with their reason. */
export function sort(collected, seed, dishes, retired = new Set()) {
    const barcodes = new Set([...seed, ...dishes].map((r) => r.barcode).filter(Boolean));
    const names = new Set([...seed, ...dishes].map((r) => r.name_bg.toLowerCase()));
    // The app shows one translation per product name.
    const english = new Map(seed.filter((r) => r.name_en).map((r) => [r.name_bg.toLowerCase(), r.name_en]));
    const out = { seed: [], dishes: [], refused: [] };
    for (const row of collected.map(withoutMaker).sort((a, b) => fromOpenFoodFacts(b) - fromOpenFoodFacts(a))) {
        const name = row.name_bg.toLowerCase();
        const why = problem(row)
            || (retired.has(row.barcode) && "retired")
            || (row.barcode && barcodes.has(row.barcode) && "barcode already there")
            || (!fromOpenFoodFacts(row) && names.has(name) && "name already there")
            || null;
        if (why) {
            out.refused.push({ row, why });
            continue;
        }
        if (row.barcode) barcodes.add(row.barcode);
        names.add(name);
        if (fromOpenFoodFacts(row) && !english.has(name)) english.set(name, row.name_en);
        out[fromOpenFoodFacts(row) ? "seed" : "dishes"].push({ ...row, serving_g: serving(row), name_en: english.get(name) || row.name_en });
    }
    return out;
}

async function main() {
    const args = process.argv.slice(2);
    const dry = args.includes("--dry-run");
    const at = args.indexOf("--private");
    const privateFile = at < 0 ? dishesFile : path.resolve(args[at + 1]);
    const files = args.filter((a, i) => !a.startsWith("--") && (at < 0 || i !== at + 1));
    const seedFile = path.join(seedDir, "bg-foods.csv");
    const seed = readCsv(seedFile);
    const dishes = fs.existsSync(privateFile) ? readCsv(privateFile) : [];
    const retired = new Set(readCsv(path.join(seedDir, "retired-products.csv")).map((r) => r.barcode));
    const { refused, ...added } = sort(files.flatMap((f) => readCsv(f)), seed, dishes, retired);
    for (const { row, why } of refused) console.log(`refused: ${row.name_bg} (${row.barcode || "no barcode"}): ${why}`);
    console.log(`${added.seed.length} new in bg-foods.csv, ${added.dishes.length} new in ${path.basename(privateFile)}, ${refused.length} refused`);
    if (dry) return;
    // Products first, then the hand-curated generic rows, as merge.mjs writes them.
    if (added.seed.length) writeCsv(seedFile, columns, [...seed.filter((r) => r.kind === "product"), ...added.seed, ...seed.filter((r) => r.kind !== "product")]);
    if (added.dishes.length) writeCsv(privateFile, columns, [...dishes, ...added.dishes]);
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) await main();
