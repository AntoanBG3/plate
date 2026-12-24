// tools/usda/build_usda_subset.py on a few made-up foods: which fiber, saturated fat and category each row ends up with.
const assert = require("node:assert/strict");
const { test } = require("node:test");
const path = require("node:path");
const { spawnSync } = require("node:child_process");

const tools = path.resolve(__dirname, "../../tools/usda");
const [KCAL, PROTEIN, FAT, CARBS, FIBER, FIBER_2011, SATURATED] = ["1008", "1003", "1004", "1005", "1079", "2033", "1258"];

let next = 1;
const food = (category, name, values = {}) =>
    [String(next++), category, name, { [KCAL]: 100, [PROTEIN]: 10, [FAT]: 5, [CARBS]: 0, ...values }];

/** Runs build() over the two downloads' foods and gives { name: [fiber, satfat] } and { name: category }, "" for unknown. */
function build(foundation, legacy = []) {
    const code = "import json, sys; sys.path.insert(0, sys.argv[1]); from build_usda_subset import build; print(json.dumps(build(json.load(sys.stdin), {})))";
    const r = spawnSync("python3", ["-B", "-c", code, tools], { input: JSON.stringify([foundation, legacy]), encoding: "utf8", timeout: 20000 });
    if (r.status !== 0) throw new Error(r.stderr);
    const [rows, zeroed] = JSON.parse(r.stdout);
    const byName = (value) => Object.fromEntries(rows.map((row) => [row[1], value(row)]));
    return { rows, zeroed, values: byName((row) => row.slice(7, 9)), categories: byName((row) => row[9]) };
}

test("a Foundation food keeps its values and takes only the missing ones from its SR Legacy namesake", () => {
    const { rows, values } = build(
        [food("Fruits and Fruit Juices", "Raspberries, raw", { [KCAL]: 51.4 }), food("Fruits and Fruit Juices", "Figs", { [FIBER]: 9.8, [FAT]: 0.9 })],
        [food("Fruits and Fruit Juices", "Raspberries, raw", { [KCAL]: 52, [FIBER]: 6.5, [SATURATED]: 0.019 }), food("Fruits and Fruit Juices", "Figs", { [FIBER]: 1, [SATURATED]: 5.6 })]);

    assert.deepEqual(values["Raspberries, raw"], [6.5, 0.02]);
    assert.equal(rows.find((r) => r[1] === "Raspberries, raw")[2], 51.4);
    assert.deepEqual(values.Figs, [9.8, ""], "a saturated fat above its own food's fat is an error");
});

test("saturated fat from a namesake with another fat content is taken as the same share of the fat", () => {
    const { values } = build(
        [food("Lamb, Veal, and Game Products", "Lamb, ground, raw", { [FAT]: 18.64 }), food("Sweets", "Sugar, granulated", { [FAT]: 0.3 })],
        [food("Lamb, Veal, and Game Products", "Lamb, ground, raw", { [FAT]: 23.41, [SATURATED]: 10.19 }), food("Sweets", "Sugar, granulated", { [FAT]: 0, [SATURATED]: 0 })]);

    assert.equal(values["Lamb, ground, raw"][1], 8.11);
    assert.equal(values["Sugar, granulated"][1], 0);
});

test("fiber by AOAC 2011.25 stands in only where the older method has none, and never for raw potatoes", () => {
    const { values } = build([
        food("Cereal Grains and Pasta", "Oats, rolled", { [FIBER_2011]: 10.42 }),
        food("Cereal Grains and Pasta", "Flour, rye", { [FIBER]: 13.68, [FIBER_2011]: 17.9 }),
        food("Vegetables and Vegetable Products", "Potatoes, russet, without skin, raw", { [FIBER_2011]: 14.93 }),
        food("Vegetables and Vegetable Products", "Sweet potatoes, orange flesh, without skin, raw", { [FIBER_2011]: 4.44 }),
    ]);

    assert.equal(values["Oats, rolled"][0], 10.42);
    assert.equal(values["Flour, rye"][0], 13.68);
    assert.equal(values["Potatoes, russet, without skin, raw"][0], "");
    assert.equal(values["Sweet potatoes, orange flesh, without skin, raw"][0], "");
});

test("plain animal foods, oil, water, wine and sugar get fiber 0; anything mixed, coated or from a plant stays unknown", () => {
    const plain = [
        ["Beef Products", "Beef, top sirloin steak, raw"], ["Dairy and Egg Products", "Cheese, cheddar"], ["Dairy and Egg Products", "Yogurt, plain, nonfat"],
        ["Finfish and Shellfish Products", "Squid (calamari), frozen, tubes only"], ["Fats and Oils", "Oil, cooking and salad"],
        ["Beverages", "Alcoholic Beverage, wine, table, red, Merlot"], ["Beverages", "Beverages, water, bottled, non-carbonated, EVIAN"], ["Sweets", "Sugar, turbinado"],
    ];
    const unknown = [
        ["Finfish and Shellfish Products", "Mollusks, clam, mixed species, cooked, breaded and fried"], ["Poultry Products", "Chicken, broilers or fryers, back, meat and skin, cooked, fried, batter"],
        ["Pork Products", "Pork, tenderloin, teriyaki-flavored"], ["Beef Products", "Beef, steak, stuffed"], ["Sausages and Luncheon Meats", "Sausage, pork, chorizo"],
        ["Dairy and Egg Products", "Yogurt, strawberry"], ["Dairy and Egg Products", "Cheese, parmesan, grated, refrigerated"], ["Fats and Oils", "Oil, flaxseed, contains added sliced flaxseed"],
        ["Vegetables and Vegetable Products", "Lettuce, iceberg, raw"], ["Fruits and Fruit Juices", "Apple juice"], ["Sweets", "Sweeteners, for baking"],
        ["Legumes and Legume Products", "Tofu, silken"], ["American Indian/Alaska Native Foods", "Oopah (tunicate), whole animal (Alaska Native)"],
    ];
    const { values, zeroed } = build([...plain, ...unknown].map(([category, name]) => food(category, name)));

    assert.deepEqual(Object.fromEntries(plain.map(([, name]) => [name, values[name][0]])), Object.fromEntries(plain.map(([, name]) => [name, 0])));
    assert.deepEqual(unknown.filter(([, name]) => values[name][0] !== ""), []);
    assert.deepEqual(zeroed.sort(), plain.map(([, name]) => name).sort());
});

test("each word for a coating, filling or additive keeps a food of a plain kind unknown", () => {
    const names = [
        "Oil, contains added sliced flaxseed", "Cheese, American, restaurant", "Chicken, wing, batter", "Chicken, wing, battered", "Chicken, wing, breaded", "Chicken, wing, breading",
        "Milk, chocolate, fluid", "Cheese, feta, whole milk, crumbled", "Fish, fish sticks, frozen", "Pork, teriyaki-flavored", "Pork, smoke flavoured", "Chicken, wing, coated with flour",
        "Chicken, wing, fried", "Cheese, cottage, with fruit", "Pork, ham, glazed", "Cheese, parmesan, grated", "Crustaceans, crab, imitation", "Fish, herring eggs on giant kelp",
        "Cheese, cottage, lactose reduced", "Cheese, mozzarella, nonfat", "Beef, ground, patty", "Cheese, pasteurized process, swiss", "Fish, sardine, canned in tomato sauce",
        "Pork, sausage", "Pork, sausages", "Turkey, diced, seasoned", "Chicken, breast, stuffed", "Turkey, with stuffing", "Egg, substitute", "Fish, surimi", "Cheese, cottage, with vegetables",
    ];
    const category = { Oil: "Fats and Oils", Cheese: "Dairy and Egg Products", Milk: "Dairy and Egg Products", Egg: "Dairy and Egg Products", Chicken: "Poultry Products", Turkey: "Poultry Products",
        Fish: "Finfish and Shellfish Products", Crustaceans: "Finfish and Shellfish Products", Pork: "Pork Products", Beef: "Beef Products" };
    const { zeroed } = build(names.map((name) => food(category[name.split(",")[0]], name)));

    assert.deepEqual(zeroed, []);
});

test("the zero-fiber rule may not cover a food USDA found fiber in", () => {
    assert.throws(() => build([food("Beef Products", "Beef, hash", { [FIBER]: 1.2 })]), /ZERO_FIBER covers 'Beef, hash'/);
});

test("saturated fat is 0 only for a food with no fat at all", () => {
    const { values } = build([food("Beverages", "Wine", { [FAT]: 0 }), food("Fruits and Fruit Juices", "Plums", { [FAT]: 0.2 })]);

    assert.deepEqual([values.Wine[1], values.Plums[1]], [0, ""]);
});

test("a food's category comes from its USDA group, except for the foods that belong elsewhere by name", () => {
    const foods = [
        ["Poultry Products", "Chicken, breast, raw", "Meat"],
        ["Dairy and Egg Products", "Cheese, cheddar", "DairyAndEggs"],
        ["Dairy and Egg Products", "Butter, salted", "FatsAndOils"],
        ["Dairy and Egg Products", "Sour dressing, non-butterfat, cultured, filled cream-type", "SaucesAndSpices"],
        ["Vegetables and Vegetable Products", "Tomato, sauce, canned, no salt added", "SaucesAndSpices"],
        ["Baked Products", "Bread, cinnamon rolls", "BreadAndGrains"],
        ["Baked Products", "Cookies, oatmeal", "SweetsAndSnacks"],
        ["Fruits and Fruit Juices", "Peaches, canned, juice pack", "Fruit"],
        ["Fruits and Fruit Juices", "Orange juice, raw", "Drinks"],
        ["Vegetables and Vegetable Products", "Lentils, sprouted, raw", "Legumes"],
        ["Soups, Sauces, and Gravies", "Soup, bean with bacon", "Dishes"],
        ["Baby Foods", "Babyfood, dinner, beef and rice", ""],
    ];
    const { categories } = build(foods.map(([group, name]) => food(group, name)));

    assert.deepEqual(categories, Object.fromEntries(foods.map(([, name, category]) => [name, category])));
});
