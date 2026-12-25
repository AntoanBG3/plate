const assert = require("node:assert/strict");
const fs = require("node:fs");
const { test } = require("node:test");
const path = require("node:path");
const { pathToFileURL } = require("node:url");

const repo = path.resolve(__dirname, "../..");
// The reference foods are compiled from third-party tables and kept out of the repository, so these checks run only
// where data/bg-dishes.csv exists in the checkout (or PLATE_BG_DISHES points to it), not in CI.
const dishes = process.env.PLATE_BG_DISHES || path.join(repo, "data/bg-dishes.csv");
const skip = !fs.existsSync(dishes) && "data/bg-dishes.csv is private and not here";

// A reference food linked by its English name to a USDA food should have about its energy; the 2026-11-21 audit found
// 38 that don't (reports/reference-foods-audit.md). Those are listed as known; a new one fails, and a fixed one has to
// leave the list so it can't come back unnoticed.
test("the seed carries every reference fix", { skip }, async () => {
    const { readCsv } = await import(pathToFileURL(path.join(repo, "tools/foods/lib.mjs")).href);
    const seed = readCsv(dishes);
    const fixes = readCsv(path.join(repo, "src/Plate.Web/Data/Seed/reference-fixes.csv"));

    assert.ok(fixes.length >= 39);
    for (const fix of fixes) {
        const row = seed.find((r) => r.kind === "generic" && r.name_bg === fix.name_bg);
        assert.ok(row, fix.name_bg);
        assert.deepEqual([row.name_en, row.kcal, row.protein, row.carbs, row.fat], [fix.name_en, fix.kcal, fix.protein, fix.carbs, fix.fat], fix.name_bg);
    }
});

test("every food on the reference fiber list is a reference food with no fiber value of its own", { skip }, async () => {
    const { readCsv } = await import(pathToFileURL(path.join(repo, "tools/foods/lib.mjs")).href);
    const seed = readCsv(dishes);
    const listed = readCsv(path.join(repo, "src/Plate.Web/Data/Seed/reference-fiber.csv")).map((r) => r.name_bg);

    assert.ok(listed.length >= 60);
    assert.deepEqual(listed.filter((name) => !seed.some((r) => r.kind === "generic" && r.name_bg === name && r.fiber === "")), []);
});

test("no new reference food disagrees with its USDA twin", { skip }, async () => {
    const { conflicts } = await import(pathToFileURL(path.join(repo, "tools/foods/audit-reference.mjs")).href);
    const known = new Set(fs.readFileSync(path.join(repo, "tools/foods/reference-conflicts.known.txt"), "utf8")
        .split("\n").map((l) => l.trim()).filter((l) => l && !l.startsWith("#")));
    const found = conflicts().map((c) => c.name_bg);

    assert.deepEqual(found.filter((n) => !known.has(n)), [], "new conflicts; see node tools/foods/audit-reference.mjs");
    assert.deepEqual([...known].filter((n) => !found.includes(n)), [], "fixed; remove these from reference-conflicts.known.txt");
});
