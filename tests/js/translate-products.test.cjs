// tools/foods/translate-products.mjs gives the seed's Bulgarian products English names; what the model answers is checked
// before it is written.
const assert = require("node:assert/strict");
const { test } = require("node:test");
const path = require("node:path");
const { pathToFileURL } = require("node:url");

const repo = path.resolve(__dirname, "../..");
const load = (file) => import(pathToFileURL(path.join(repo, file)).href);

test("an answer has to be in Latin letters with the numbers of the Bulgarian name", async () => {
    const { accept } = await load("tools/foods/translate-products.mjs");
    assert.equal(accept("Кисело мляко 3,6%", " Yogurt  3.6% "), "Yogurt 3.6%");
    assert.equal(accept("Типов Хляб", "Type 500 brown bread"), null);
    assert.equal(accept("Кисело мляко 2%", "Yogurt"), null);
    assert.equal(accept("Боза", "Боза"), null);
    assert.equal(accept("Боза", ""), null);
    assert.equal(accept("Боза", undefined), null);
});

test("each Bulgarian name without an English one is sent once", async () => {
    const { untranslated } = await load("tools/foods/translate-products.mjs");
    const row = (kind, name_bg, name_en) => ({ kind, name_bg, name_en });
    const rows = [row("product", "Хляб", ""), row("product", "ХЛЯБ", ""), row("product", "Боза", "Boza"), row("product", "Snickers", ""), row("generic", "Гювеч", "")];
    assert.deepEqual(untranslated(rows).map((r) => r.name_bg), ["Хляб"]);
    assert.deepEqual(untranslated(rows, new Set(["Боза"])), []);
});

test("the seed has no HTML codes in its names", async () => {
    const { readCsv } = await load("tools/foods/lib.mjs");
    const coded = readCsv(path.join(repo, "src/Plate.Web/Data/Seed/bg-foods.csv")).filter((r) => /&(\w+|#\w+);/.test(r.name_bg + r.name_en + r.brand));
    assert.deepEqual(coded.map((r) => r.name_bg), []);
});

test("the seed's English product names are ones the tool would accept", async () => {
    const { accept } = await load("tools/foods/translate-products.mjs");
    const { readCsv } = await load("tools/foods/lib.mjs");
    const named = readCsv(path.join(repo, "src/Plate.Web/Data/Seed/bg-foods.csv")).filter((r) => r.kind === "product" && r.name_en);
    assert.ok(named.length > 400);
    const byName = new Map(named.map((r) => [r.name_bg.toLowerCase(), r.name_en]));
    assert.deepEqual(named.filter((r) => byName.get(r.name_bg.toLowerCase()) !== r.name_en).map((r) => r.name_bg), [], "one translation per name");
    assert.deepEqual(named.filter((r) => accept(r.name_bg, r.name_en) !== r.name_en).map((r) => [r.name_bg, r.name_en]), []);
});
