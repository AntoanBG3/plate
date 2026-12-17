// mergeTranslations in tools/i18n/translate.mjs: strings.bg.json is edited in place, never re-sorted (AGENTS.md).
const assert = require("node:assert/strict");
const { execFileSync } = require("node:child_process");
const fs = require("node:fs");
const os = require("node:os");
const { test } = require("node:test");
const path = require("node:path");
const { pathToFileURL } = require("node:url");

const scriptPath = path.resolve(__dirname, "../../tools/i18n/translate.mjs");
const load = () => import(pathToFileURL(scriptPath).href);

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

test("importing the module does not run the translator", () => {
    const out = execFileSync(process.execPath, [
        "--input-type=module",
        "-e",
        `const mod = await import(${JSON.stringify(pathToFileURL(scriptPath).href)}); if (typeof mod.mergeTranslations !== "function") process.exit(2);`,
    ], { encoding: "utf8" });
    assert.equal(out, "");
});

test("running the script through a symlink executes main", () => {
    const dir = fs.mkdtempSync(path.join(os.tmpdir(), "plate-translate-"));
    const link = path.join(dir, "translate-link.mjs");
    try {
        fs.symlinkSync(scriptPath, link);
        const out = execFileSync(process.execPath, [link, "--dry-run"], { encoding: "utf8" });
        assert.match(out, /\d+ strings, \d+ to translate/);
    } finally {
        fs.rmSync(dir, { recursive: true, force: true });
    }
});
