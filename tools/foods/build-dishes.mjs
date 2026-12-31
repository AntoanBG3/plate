// Works out the home-cooked dishes in common-dishes.json and writes them to common-dishes.csv, in the seed's columns.
//
//   node tools/foods/build-dishes.mjs
//
// Each dish lists raw ingredients in grams, by their English name in usda-foods.csv, and what the finished dish weighs
// (cooked_g), which carries the water it took up or lost. Oil is what stays in the dish. "dish:" uses another dish of the
// file, and a dish marked "part" is only used that way. USDA has no сирене, кашкавал, луканка or кебапче, so feta,
// provolone, dry pork salami and cooked ground pork stand in for them. Its hazelnut spread and sliced ham have impossible
// saturated fat, so the spread is a part of its own and the ham another cut. The values are estimates (basis "estimate") and
// the app says so beside them. Copy the rows into the seed after a change; tests/js/curated-foods.test.cjs checks both.
import fs from "node:fs";
import path from "node:path";
import { pathToFileURL } from "node:url";
import { here, repo, readCsv, writeCsv } from "./lib.mjs";

const NUTRIENTS = ["kcal", "protein", "carbs", "fat", "fiber", "satfat"];
const columns = ["kind", "barcode", "name_bg", "name_en", "brand", "kcal", "protein", "carbs", "fat", "serving_g", "source", "fiber", "satfat", "piece_g", "basis", "category"];
const SOURCE = "Worked out from its ingredients in USDA FoodData Central, see tools/foods/common-dishes.json";

/** The dishes as seed rows. Throws on an ingredient the USDA file lacks and on a finished weight that can't be right. */
export function dishRows(dishes, usda) {
    const foods = new Map(usda.map((f) => [f.name, f]));
    const byName = new Map(dishes.map((d) => [d.name_bg, d]));

    const per100 = (dish) => {
        const total = Object.fromEntries(NUTRIENTS.map((n) => [n, 0]));
        let solids = 0;
        for (const [name, grams] of Object.entries(dish.ingredients)) {
            const part = name.startsWith("dish:") ? byName.get(name.slice(5)) : null;
            const food = part ? per100(part) : foods.get(name);
            if (!food) throw new Error(`${dish.name_bg}: no "${name}" in usda-foods.csv`);
            for (const n of NUTRIENTS) {
                if (food[n] === "" || food[n] === undefined) throw new Error(`${dish.name_bg}: "${name}" has no ${n}`);
                total[n] += (+food[n] * grams) / 100;
            }
            // Even coconut's fat is under 90% saturated; USDA's hazelnut spread says 96%, twice what the labels say.
            if (+food.fat > 5 && +food.satfat > 0.92 * food.fat) throw new Error(`${dish.name_bg}: "${name}" has ${food.satfat} g of saturated fat in ${food.fat} g of fat`);
            solids += ((+food.protein + +food.carbs + +food.fat) * grams) / 100;
        }
        if (solids > dish.cooked_g) throw new Error(`${dish.name_bg}: ${Math.round(solids)} g of solids can't weigh ${dish.cooked_g} g`);
        return Object.fromEntries(NUTRIENTS.map((n) => [n, (total[n] * 100) / dish.cooked_g]));
    };

    return dishes.filter((d) => !d.part).map((dish) => {
        const values = per100(dish);
        const shown = (n, digits) => String(+values[n].toFixed(digits));
        return {
            kind: "generic", barcode: "", name_bg: dish.name_bg, name_en: dish.name_en, brand: "",
            kcal: shown("kcal", 0), protein: shown("protein", 1), carbs: shown("carbs", 1), fat: shown("fat", 1),
            serving_g: String(dish.serving_g ?? ""), source: SOURCE, fiber: shown("fiber", 1), satfat: shown("satfat", 1),
            piece_g: String(dish.piece_g ?? ""), basis: "estimate", category: dish.category,
        };
    });
}

export const readDishes = () => dishRows(JSON.parse(fs.readFileSync(path.join(here, "common-dishes.json"), "utf8")),
    readCsv(path.join(repo, "src/Plate.Web/Data/Seed/usda-foods.csv")));

if (import.meta.url === pathToFileURL(process.argv[1]).href) {
    const rows = readDishes();
    writeCsv(path.join(here, "common-dishes.csv"), columns, rows);
    console.log(`${rows.length} dishes written to tools/foods/common-dishes.csv`);
}
