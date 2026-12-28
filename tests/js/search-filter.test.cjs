const assert = require("node:assert/strict");
const { test } = require("node:test");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const web = path.resolve(__dirname, "../../src/Plate.Web");

// The list filter from motion.js, run on its own.
function loadFilter() {
    const source = fs.readFileSync(path.join(web, "wwwroot/js/motion.js"), "utf8");
    const start = source.indexOf("    function sameWord(");
    const end = source.indexOf('\n    document.addEventListener("input"', start);
    assert.ok(start >= 0 && end > start);
    const context = {};
    vm.createContext(context);
    vm.runInContext(source.slice(start, end) + "\nthis.filterMatches = filterMatches;", context);
    return context.filterMatches;
}

// The exercise picker's rows as ExercisePicker.cshtml writes them in Bulgarian: that name, then the English one.
function library() {
    const seed = fs.readFileSync(path.join(web, "Data/Seed/ExerciseSeed.cs"), "utf8");
    const bg = JSON.parse(fs.readFileSync(path.join(web, "Resources/strings.bg.json"), "utf8"));
    const names = [...seed.matchAll(/^\s*E\("([^"]+)"/gm)].map((m) => m[1]);
    assert.ok(names.length > 80);
    return names.map((name) => ({ name, text: `${bg[name]} ${name}` }));
}

const filterMatches = loadFilter();
const exercises = library();
const find = (query) => exercises.filter((e) => filterMatches(query, e.text)).map((e) => e.name);

test("an empty search shows everything", () => {
    assert.equal(find("").length, exercises.length);
    assert.equal(find("   ").length, exercises.length);
});

test("other forms of a word find the exercise", () => {
    assert.deepEqual(find("hip abductor"), ["Hip abduction machine", "Cable hip abduction"]);
    assert.deepEqual(find("cable flies"), ["Cable fly"]);
    assert.deepEqual(find("cable flyes"), ["Cable fly"]);
    assert.ok(find("rows").includes("Seated cable row"));
    assert.ok(find("bayesian curls").includes("Bayesian curl"));
    assert.ok(find("клекове").includes("Squat"));
});

test("words can come in any order and be typed partly", () => {
    assert.deepEqual(find("row cable"), ["Seated cable row"]);
    assert.deepEqual(find("abd"), ["Hip abduction machine", "Cable hip abduction"]);
    assert.deepEqual(find("cable hip abd"), ["Cable hip abduction"]);
});

test("spaces and hyphens don't matter", () => {
    assert.ok(find("pull down").includes("Lat pulldown"));
    assert.ok(find("pushup").includes("Push-up"));
    assert.ok(find("push ups").includes("Push-up"));
});

test("plain text matches still work, in either language", () => {
    assert.ok(find("bench pr").includes("Bench press"));
    assert.ok(find("гребане на долен").includes("Seated cable row"));
    assert.ok(find("ulldow").includes("Lat pulldown"));
});

test("a different word is not taken for another form", () => {
    assert.ok(!find("upright").includes("Push-up"));
    assert.ok(!find("pullover").includes("Pull-up"));
    assert.ok(!find("pushdown").includes("Push-up"));
    assert.ok(!find("lateral").includes("Lat pulldown"));
    // ExercisePickerTests creates "Landmine press" from a search with no match.
    assert.deepEqual(find("landmine press"), []);
});
