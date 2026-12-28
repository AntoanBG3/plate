const assert = require("node:assert/strict");
const { test } = require("node:test");
const path = require("node:path");
const { pathToFileURL } = require("node:url");

const load = () => import(pathToFileURL(path.resolve(__dirname, "../../tools/foods/add-foods.mjs")).href);
const OFF = "https://world.openfoodfacts.org/product/3800102751490";
const row = (over = {}) => ({
    kind: "product", barcode: "3800102751490", name_bg: "Халва 50%", name_en: "Halva 50%", brand: "", kcal: "560", protein: "14", carbs: "45", fat: "36",
    serving_g: "", source: OFF, fiber: "", satfat: "", piece_g: "", basis: "", category: "SweetsAndSnacks", ...over,
});
const generic = (over = {}) => row({ kind: "generic", barcode: "", source: "https://maker.example/halva", basis: "label", ...over });

test("a row with values that can't be right is refused", async () => {
    const { problem } = await load();
    assert.equal(problem(row()), null);
    assert.equal(problem(generic()), null);
    assert.equal(problem(row({ protein: "" })), "a value is missing");
    assert.equal(problem(row({ satfat: "40" })), "impossible values");
    assert.equal(problem(row({ carbs: "60" })), "impossible values");
    assert.equal(problem(row({ kcal: "300" })), "energy doesn't fit the macros");
    assert.equal(problem(row({ barcode: "3800102751491" })), "wrong kind or barcode");
    assert.equal(problem(generic({ barcode: "3800102751490" })), "wrong kind or barcode");
    assert.equal(problem(row({ name_en: "Halva" })), "no usable English name", "the percentage is lost");
    assert.equal(problem(row({ name_en: "Халва 50%" })), "no usable English name");
    assert.equal(problem(row({ category: "Sweets" })), "no category");
    assert.equal(problem(row({ source: "" })), "no source");
});

test("only Open Food Facts rows go to the committed seed, and nothing is added twice", async () => {
    const { sort } = await load();
    const maker = generic({ name_bg: "Тахан", name_en: "Tahini" });
    const sameName = generic({ name_bg: "ХАЛВА 50%" });
    const known = generic({ name_bg: "Боза", name_en: "Boza" });
    const retired = row({ barcode: "3800102750523", name_bg: "Мюсли", name_en: "Muesli" });
    const out = sort([sameName, maker, known, retired, row()], [], [known], new Set(["3800102750523"]));
    assert.deepEqual(out.seed.map((r) => r.name_bg), ["Халва 50%"]);
    assert.deepEqual(out.dishes.map((r) => r.name_bg), ["Тахан"]);
    assert.deepEqual(out.refused.map((r) => r.why).sort(), ["name already there", "name already there", "retired"]);
});

test("a whole pack given as the serving is left out", async () => {
    const { serving } = await load();
    assert.equal(serving(row({ serving_g: "30" })), "30");
    assert.equal(serving(row({ serving_g: "400", category: "DairyAndEggs" })), "");
    assert.equal(serving(row({ serving_g: "500", category: "Drinks" })), "500");
    assert.equal(serving(row({ serving_g: "750", category: "Drinks" })), "");
});

test("an Open Food Facts product loses the maker at the end of its name, and may share one", async () => {
    const { sort } = await load();
    const ayran = row({ name_bg: "Айрян, Верея", name_en: "Ayran yogurt drink, Vereya", brand: "Верея", kcal: "31", protein: "1.7", carbs: "2.4", fat: "1.6" });
    const other = { ...ayran, barcode: "3800102750523", name_bg: "Айрян", name_en: "Ayran", brand: "Домлян" };
    const cut = row({ barcode: "4006381333931", name_bg: "Типов хляб, нарязан", name_en: "Sliced brown bread", brand: "Fantastico", kcal: "240", protein: "8", carbs: "45", fat: "2" });
    const maker = generic({ name_bg: "Кашкавал, Домлян", name_en: "Kashkaval, Domlyan", brand: "Домлян", kcal: "390", protein: "25", carbs: "1", fat: "32" });
    const out = sort([ayran, other, cut, maker], [], []);
    assert.deepEqual(out.refused, []);
    assert.deepEqual(out.seed.map((r) => [r.name_bg, r.name_en]), [["Айрян", "Ayran yogurt drink"], ["Айрян", "Ayran yogurt drink"], ["Типов хляб, нарязан", "Sliced brown bread"]]);
    assert.equal(out.dishes[0].name_bg, "Кашкавал, Домлян");
});
