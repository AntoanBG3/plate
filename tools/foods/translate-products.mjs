// Adds English names to the Bulgarian products in src/Plate.Web/Data/Seed/bg-foods.csv (column name_en) with an LLM
// through OpenRouter (tools/foods/lib.mjs), so an English search finds them too.
//
//   node tools/foods/translate-products.mjs [--names <file>] [--dry-run]
//
// Only products without an English name are sent, each different name once; run again to go on where it stopped or to
// retry refused answers. --names takes a file with one Bulgarian name per line and translates only those.
import fs from "node:fs";
import path from "node:path";
import { pathToFileURL } from "node:url";
import { repo, llm, usage, readCsv, writeCsv, pool } from "./lib.mjs";

const file = path.join(repo, "src/Plate.Web/Data/Seed/bg-foods.csv");
const CYRILLIC = /\p{Script=Cyrillic}/u;

const SYSTEM = `You give Bulgarian supermarket products the English name a person would type to find them in a food diary.
You get a JSON array; each item has an index, the product's Bulgarian name, a brand that sells it and its food category.
- Translate the food itself, in natural word order, singular or plural as in the Bulgarian: "Кисело мляко 2%" is
  "Yogurt 2%", "Пълнозърнест хляб" is "Whole grain bread", "Спагети №6" is "Spaghetti No. 6".
- Keep every number, percentage and flavour. Never add anything the name doesn't say, such as raw, cooked, plain or a fat level.
- Bulgarian white cheese: "сирене" is "White brined cheese", "краве сирене" is "Cow's milk white brined cheese"; "кашкавал" is
  "Kashkaval yellow cheese"; "крема сирене" is "Cream cheese". "Кайма" is "Minced meat", "вафла" is "Wafer", "извара" is
  "Curd cheese", "кренвирш" is "Frankfurter".
- Foods known by their own name keep it, with what they are: "Лютеница" is "Lyutenitsa pepper and tomato spread",
  "Луканка" is "Lukanka dry sausage", "Боза" is "Boza".
- Product and variety names ("Троя", "Добруджа") are written in Latin letters. Leave the brand out unless it is in the name.
- Latin letters only. Fix obvious typing errors. At most 100 characters.
Return one entry per item, with the item's index.`;

const numbers = (text) => (text.match(/\d+(?:[.,]\d+)?/g) || []).map((n) => n.replace(",", ".")).sort().join(" ");

/** The proposed name, tidied, or null when it can't stand: empty, too long, still in Cyrillic, or with other numbers than the Bulgarian one. */
export function accept(bulgarian, proposed) {
    const name = (proposed || "").replace(/\s+/g, " ").trim();
    return !name || name.length > 100 || CYRILLIC.test(name) || numbers(name) !== numbers(bulgarian) ? null : name;
}

/** Names that differ only in capitals get one translation. */
const key = (row) => row.name_bg.toLowerCase();

/** One row per different Bulgarian name that has no English one yet. A name already in Latin letters needs none. */
export function untranslated(rows, only) {
    const byName = new Map();
    for (const r of rows) {
        if (r.kind === "product" && !r.name_en && CYRILLIC.test(r.name_bg) && !byName.has(key(r)) && (!only || only.has(r.name_bg))) byName.set(key(r), r);
    }
    return [...byName.values()];
}

async function main() {
    const args = process.argv.slice(2);
    const namesAt = args.indexOf("--names");
    const only = namesAt < 0 ? null : new Set(fs.readFileSync(args[namesAt + 1], "utf8").split("\n").filter(Boolean));
    const rows = readCsv(file);
    const todo = untranslated(rows, only);
    console.log(`${rows.length} rows, ${todo.length} names to translate`);
    if (args.includes("--dry-run") || todo.length === 0) return;

    const batches = [];
    for (let i = 0; i < todo.length; i += 80) batches.push(todo.slice(i, i + 80));
    const english = new Map();
    let refused = 0;
    await pool(batches, 4, async (batch) => {
        const out = await llm({
            system: SYSTEM,
            prompt: JSON.stringify(batch.map((r, index) => ({ index, name: r.name_bg, brand: r.brand, category: r.category }))),
            schema: { type: "array", items: { type: "object", properties: { index: { type: "integer" }, name: { type: "string" } } } },
            temperature: 0.2,
        }).catch((e) => (console.error(`batch failed: ${e.message}`), []));
        for (const o of out || []) {
            const row = batch[o.index];
            if (!row) continue;
            const name = accept(row.name_bg, o.name);
            if (name) {
                english.set(key(row), name);
            } else {
                refused++;
                console.log(`refused: ${row.name_bg} -> ${o.name}`);
            }
        }
    });

    writeCsv(file, Object.keys(rows[0]), rows.map((r) => (r.kind === "product" && !r.name_en && english.has(key(r)) ? { ...r, name_en: english.get(key(r)) } : r)));
    console.log(`${english.size} names written, ${refused} refused, ${untranslated(readCsv(file)).length} left`);
    console.log(`${usage.calls} calls, ${usage.input} input and ${usage.output} output tokens, $${usage.cost.toFixed(4)}`);
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) await main();
