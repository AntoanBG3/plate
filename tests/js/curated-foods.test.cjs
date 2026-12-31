const assert = require("node:assert/strict");
const { test } = require("node:test");
const path = require("node:path");
const { pathToFileURL } = require("node:url");

const repo = path.resolve(__dirname, "../..");

// tools/foods/merge.mjs rewrites the seed from its sources and appends the hand-curated files; a curated row missing
// from the seed means the seed was edited or regenerated without them.
test("the food seed has every hand-curated row unchanged", async () => {
    const { readCsv } = await import(pathToFileURL(path.join(repo, "tools/foods/lib.mjs")).href);
    const seed = new Set(readCsv(path.join(repo, "src/Plate.Web/Data/Seed/bg-foods.csv")).map((r) => JSON.stringify(r)));
    const curated = ["lidl-bakery.csv", "mixed-drinks.csv", "common-dishes.csv"].flatMap((file) => readCsv(path.join(repo, "tools/foods", file)));

    assert.ok(curated.length >= 100);
    assert.deepEqual(curated.filter((r) => !seed.has(JSON.stringify(r))).map((r) => r.name_bg), []);
});

test("the common dishes are what their recipes come to", async () => {
    const { readCsv } = await import(pathToFileURL(path.join(repo, "tools/foods/lib.mjs")).href);
    const { readDishes, dishRows } = await import(pathToFileURL(path.join(repo, "tools/foods/build-dishes.mjs")).href);
    const written = readCsv(path.join(repo, "tools/foods/common-dishes.csv"));

    assert.deepEqual(written.map((r) => JSON.stringify(r)), readDishes().map((r) => JSON.stringify(r)), "run node tools/foods/build-dishes.mjs");
    assert.equal(new Set(written.map((r) => r.name_bg)).size, written.length);
    for (const r of written) {
        const fromMacros = 4 * r.protein + 4 * r.carbs + 9 * r.fat;
        assert.ok(Math.abs(fromMacros - r.kcal) <= Math.max(8, r.kcal * 0.08), `${r.name_bg}: ${r.kcal} kcal but ${fromMacros.toFixed(0)} from its macros`);
    }

    const flour = { name: "Flour", kcal: "360", protein: "10", carbs: "76", fat: "1", fiber: "3", satfat: "0.2" };
    const dish = { name_bg: "Питка", name_en: "Bread", category: "BreadAndGrains", cooked_g: 150, ingredients: { Flour: 100 } };
    assert.equal(dishRows([dish], [flour])[0].kcal, "240");
    assert.throws(() => dishRows([{ ...dish, cooked_g: 60 }], [flour]), /can't weigh/);
    assert.throws(() => dishRows([{ ...dish, ingredients: { Flower: 100 } }], [flour]), /no "Flower"/);
    assert.throws(() => dishRows([dish], [{ ...flour, fat: "29.73", satfat: "28.42", carbs: "20" }]), /saturated fat/);
});
