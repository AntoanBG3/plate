// mergeTranslations in tools/i18n/translate.mjs: strings.bg.json is edited in place, never re-sorted (AGENTS.md).
const assert = require("node:assert/strict");
const { test } = require("node:test");
const path = require("node:path");
const { pathToFileURL } = require("node:url");

const load = () => import(pathToFileURL(path.resolve(__dirname, "../../tools/i18n/translate.mjs")).href);

test("existing keys keep their order and new keys are appended in catalogue order", async () => {
    const { mergeTranslations } = await load();
    const existing = { "Zebra": "Зебра", "Apple": "Ябълка", "Mango": "Манго" };
    const keyOrder = ["Apple", "Banana", "Cherry", "Mango", "Zebra"];

    const merged = mergeTranslations(existing, { "Cherry": "Череша", "Banana": "Банан" }, keyOrder);

    assert.deepEqual(Object.keys(merged), ["Zebra", "Apple", "Mango", "Banana", "Cherry"]);
    assert.equal(merged["Zebra"], "Зебра");
    assert.equal(merged["Banana"], "Банан");
});

test("the order of new keys does not depend on the order they were translated in", async () => {
    const { mergeTranslations } = await load();
    const keyOrder = ["a", "b", "c"];
    const first = mergeTranslations({}, { c: "3", a: "1", b: "2" }, keyOrder);
    const second = mergeTranslations({}, { b: "2", c: "3", a: "1" }, keyOrder);
    assert.deepEqual(Object.keys(first), ["a", "b", "c"]);
    assert.deepEqual(Object.keys(second), ["a", "b", "c"]);
});

test("a retranslated key is updated where it already is", async () => {
    const { mergeTranslations } = await load();
    const merged = mergeTranslations({ "B": "old", "A": "keep" }, { "B": "new" }, ["A", "B"]);
    assert.deepEqual(Object.entries(merged), [["B", "new"], ["A", "keep"]]);
});

test("keys no longer in the English catalogue are left untouched", async () => {
    const { mergeTranslations } = await load();
    const merged = mergeTranslations({ "Gone": "Изчезнал", "Here": "Тук" }, { "New": "Ново" }, ["Here", "New"]);
    assert.deepEqual(Object.keys(merged), ["Gone", "Here", "New"]);
});

test("importing the module does not run the translator", async () => {
    const { mergeTranslations } = await load();
    assert.equal(typeof mergeTranslations, "function");
});
