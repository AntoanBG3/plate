#!/usr/bin/env python3
"""Builds src/Plate.Web/Data/Seed/usda-foods.csv from USDA FoodData Central (public domain, CC0).

Uses the Foundation Foods and SR Legacy CSV downloads and keeps, per food, energy (kcal), protein,
carbohydrate, fat, fiber and saturated fat per 100 g. The last two are blank where they aren't known; blank is not
zero. A Foundation food without one of them takes it from a later entry of the same name (Foundation's own newer copy or
the SR Legacy food), and a food that by its kind holds no fiber (ZERO_FIBER below) gets 0. The script ends by listing
the foods that rule set to 0, for review.
The food's category in the app comes from USDA's food group (CATEGORIES and OTHER_CATEGORY below).
Bulgarian names already in the CSV (added by tools/foods/translate-usda.mjs) are kept by fdc_id.
Run once when updating the subset:

    python3 tools/usda/build_usda_subset.py
"""
import csv
import io
import re
import subprocess
import sys
import zipfile
from pathlib import Path

SOURCES = [
    "https://fdc.nal.usda.gov/fdc-datasets/FoodData_Central_foundation_food_csv_2026-04-30.zip",
    "https://fdc.nal.usda.gov/fdc-datasets/FoodData_Central_sr_legacy_food_csv_2018-04.zip",
]
OUT = Path(__file__).resolve().parents[2] / "src/Plate.Web/Data/Seed/usda-foods.csv"

# FoodData Central nutrient ids, best first where there are alternatives.
ENERGY = ["1008", "2048", "2047"]   # Energy kcal; Atwater specific; Atwater general
PROTEIN = ["1003"]
FAT = ["1004"]
CARBS = ["1005", "1050"]            # by difference; by summation
FIBER = ["1079", "2033"]            # total dietary fiber; the same by AOAC 2011.25
SATURATED = ["1258"]                # total saturated fatty acids

# AOAC 2011.25 (2033) counts resistant starch, which is most of its 14 g for a raw potato (1 to 2 g by the older method)
# and is gone once the potato is cooked. Unknown is better for these.
STARCHY_RAW = re.compile(r"^(sweet )?potatoes,.*\braw\b", re.IGNORECASE)

# Foods that hold no fiber by what they are: animal foods, plain oil, water, wine, brewed tea and refined sugar. By USDA
# food category, the ways a food's name can start for the rule to apply. Used only where USDA has no value. Everything
# else stays blank, however low its carbohydrate: that alone proves nothing, and labels round it.
ZERO_FIBER = {
    "Dairy and Egg Products": ["Buttermilk,", "Cheese,", "Cottage cheese,", "Cream cheese,", "Cream,", "Egg,", "Eggs,", "Milk,", "Yogurt, plain,", "Yogurt, Greek, plain,"],
    "Fats and Oils": ["Oil,"],
    "Poultry Products": ["Chicken,", "Duck,", "Turkey,"],
    "Pork Products": ["Pork,"],
    "Beef Products": ["Beef,"],
    "Lamb, Veal, and Game Products": ["Bison,", "Game meat,", "Lamb,", "Veal,"],
    "Finfish and Shellfish Products": [
        "Anchovies,", "Cod,", "Crustaceans,", "Fish,", "Halibut,", "Lobster,", "Mahi mahi,", "Mollusks,", "Scallops,", "Sea bass,", "Snapper,",
        "Snow crab,", "Squid (calamari),", "Swordfish,", "Tuna,",
    ],
    "Beverages": [
        "Alcoholic beverage, wine, table,", "Beverages, DANNON, water,", "Beverages, The COCA-COLA company, DASANI, water,", "Beverages, water,",
        "Beverages, WENDY'S, tea, ready-to-drink, unsweetened", "Water,",
    ],
    "Sweets": ["Sugar,", "Sugars,"],
    # Tunicates (ascidians, oopah) are left out on purpose: their tunic is cellulose.
    "American Indian/Alaska Native Foods": [
        "Bear,", "Buffalo,", "Caribou,", "Chiton,", "Cockles,", "Deer (venison),", "Duck,", "Elk,", "Fish,", "Moose,", "Mutton,", "Octopus", "Oil,",
        "Owl,", "Sea cucumber,", "Sea lion,", "Seal,", "Squirrel,", "Tea,", "Walrus,", "Whale,",
    ],
}

# Words that mean such a food has something else in it, or that USDA itself finds fiber in some of its kind: coatings,
# sauces and seasonings, sausages, process cheese with its thickeners, grated and crumbled cheese with its cellulose
# against caking.
NOT_PLAIN = re.compile(
    r"\b(added sliced|american|batter|battered|breaded|breading|chocolate|crumbled|fish sticks|flavou?red|flour|fried|fruit|glazed|grated|imitation|kelp|lactose reduced|"
    r"mozzarella, nonfat|patty|process|sauce|sausages?|seasoned|stuffed|stuffing|substitute|surimi|vegetables)\b", re.IGNORECASE)


# The app's food category (FoodCategory in Plate.Core) for each of USDA's food groups. Baby foods and the foods of
# indigenous peoples hold everything at once, so they get none.
CATEGORIES = {
    "Beef Products": "Meat",
    "Lamb, Veal, and Game Products": "Meat",
    "Pork Products": "Meat",
    "Poultry Products": "Meat",
    "Sausages and Luncheon Meats": "Meat",
    "Finfish and Shellfish Products": "FishAndSeafood",
    "Dairy and Egg Products": "DairyAndEggs",
    "Baked Products": "BreadAndGrains",
    "Breakfast Cereals": "BreadAndGrains",
    "Cereal Grains and Pasta": "BreadAndGrains",
    "Legumes and Legume Products": "Legumes",
    "Vegetables and Vegetable Products": "Vegetables",
    "Fruits and Fruit Juices": "Fruit",
    "Nut and Seed Products": "NutsAndSeeds",
    "Fats and Oils": "FatsAndOils",
    "Snacks": "SweetsAndSnacks",
    "Sweets": "SweetsAndSnacks",
    "Beverages": "Drinks",
    "Fast Foods": "Dishes",
    "Meals, Entrees, and Side Dishes": "Dishes",
    "Restaurant Foods": "Dishes",
    "Soups, Sauces, and Gravies": "SaucesAndSpices",
    "Spices and Herbs": "SaucesAndSpices",
}

# Foods that belong elsewhere than the rest of their group, by their name. The first rule that fits decides.
OTHER_CATEGORY = [
    ("Baked Products", r"^leavening agents", "SaucesAndSpices"),
    ("Baked Products", r"^bread,|\b(crispbread|matzo|toast)\b", "BreadAndGrains"),
    ("Baked Products", r"^(archway|cake|cinnamon buns|cream puff|croissants|danish pastry|doughnuts|muffins?|pan dulce|pastry|pie|strudel|sweet rolls|tart),|"
                       r"\b(chocolate|cinnamon rolls|cookies?|crackers?|cream (cones|puff)|muffin mix|toaster pastries|wafers)\b", "SweetsAndSnacks"),
    ("Cereal Grains and Pasta", r"^chia seeds", "NutsAndSeeds"),
    ("Dairy and Egg Products", r"^butter( oil)?,", "FatsAndOils"),
    ("Dairy and Egg Products", r"\bice cream\b|^(milk dessert bar|dulce de leche)", "SweetsAndSnacks"),
    ("Dairy and Egg Products", r"^(beverage|milk shakes)|supplement", "Drinks"),
    ("Dairy and Egg Products", r"^sour dressing", "SaucesAndSpices"),
    ("Fast Foods", r"\b(cinnamon rolls|frosty|ice cream|mcflurry|parfait|sundae)\b", "SweetsAndSnacks"),
    ("Fast Foods", r"\b(shake|smoothie)\b", "Drinks"),
    ("Fats and Oils", r"\bdressing\b|^(mayonnaise|sandwich spread)", "SaucesAndSpices"),
    ("Fruits and Fruit Juices", r"^[^,]*\b(juice|nectar)\b", "Drinks"),
    ("Fruits and Fruit Juices", r"^olives", "Vegetables"),
    ("Legumes and Legume Products", r"^peanut", "NutsAndSeeds"),
    ("Legumes and Legume Products", r"\bsoy ?milk\b", "Drinks"),
    ("Legumes and Legume Products", r"^(miso|soy sauce)", "SaucesAndSpices"),
    ("Nut and Seed Products", r"coconut water", "Drinks"),
    ("Soups, Sauces, and Gravies", r"\b(chowder|soup)\b", "Dishes"),
    ("Vegetables and Vegetable Products", r"^[^,]*\bjuice\b", "Drinks"),
    ("Vegetables and Vegetable Products", r"^(beans|broadbeans|cowpeas|edamame|hyacinth-beans|lentils|lima beans|mung beans|peas|pigeonpeas|soybeans|winged beans|yardlong bean)\b", "Legumes"),
    ("Vegetables and Vegetable Products", r"^(catsup|ketchup|pickle relish|tomato,? (products, canned, )?sauce|wasabi|yeast extract)", "SaucesAndSpices"),
    ("Vegetables and Vegetable Products", r"^(corn pudding|potato pancakes|potato salad|spinach souffle)", "Dishes"),
]


def read_zip(url):
    # curl rather than urllib: python.org builds on macOS ship without CA certificates.
    print(f"downloading {url}", file=sys.stderr)
    data = subprocess.run(["curl", "-sfL", "--max-time", "600", url], check=True, capture_output=True).stdout
    return zipfile.ZipFile(io.BytesIO(data))


def member(archive, name):
    path = next(n for n in archive.namelist() if n.endswith("/" + name) or n == name)
    return io.TextIOWrapper(archive.open(path), encoding="utf-8")


def first(values, ids):
    for i in ids:
        if i in values:
            return values[i]
    return None


def has_no_fiber(category, name):
    return any(name.lower().startswith(start.lower()) for start in ZERO_FIBER.get(category, [])) and not NOT_PLAIN.search(name)


def category_of(group, name):
    """The app's category of a food, or blank when it has none."""
    for of_group, names, category in OTHER_CATEGORY:
        if of_group == group and re.search(names, name, re.IGNORECASE):
            return category
    return CATEGORIES.get(group, "")


def read_foods(archive):
    """The foods of one download as (fdc_id, category, name, values by nutrient id)."""
    wanted = set(ENERGY + PROTEIN + FAT + CARBS + FIBER + SATURATED)
    kinds = {"foundation_food", "sr_legacy_food"}
    categories = {r["id"]: r["description"] for r in csv.DictReader(member(archive, "food_category.csv"))}
    foods = {r["fdc_id"]: r for r in csv.DictReader(member(archive, "food.csv")) if r["data_type"] in kinds}
    nutrients = {}
    for r in csv.DictReader(member(archive, "food_nutrient.csv")):
        if r["fdc_id"] in foods and r["nutrient_id"] in wanted and r["amount"]:
            nutrients.setdefault(r["fdc_id"], {})[r["nutrient_id"]] = float(r["amount"])
    return [(i, categories.get(r["food_category_id"], ""), r["description"].strip(), nutrients.get(i, {})) for i, r in foods.items()]


def build(sources, names_bg):
    """
    The CSV's rows from the downloads' foods, Foundation first, and the names of the foods ZERO_FIBER set to 0.
    The first entry of a name wins, so Foundation over the older SR Legacy; later ones only fill the fiber and saturated
    fat it lacks. Two entries of a name can differ in fat (ground lamb: 18.6 and 23.4 g), so saturated fat is taken as the
    same share of the fat.
    """
    foods = {}
    for source in sources:
        for fdc_id, category, name, values in source:
            kcal, protein, fat = first(values, ENERGY), first(values, PROTEIN), first(values, FAT)
            if None in (kcal, protein, fat) or kcal > 900:
                continue
            fiber = first(values, FIBER[:1] if STARCHY_RAW.search(name) else FIBER)
            known = foods.setdefault(name.lower(), {
                "fdc_id": fdc_id, "category": category, "name": name, "kcal": kcal, "protein": protein, "carbs": first(values, CARBS), "fat": fat,
                "fiber": None, "saturated": None,
            })
            if known["fiber"] is None:
                known["fiber"] = fiber
            saturated = first(values, SATURATED)
            if known["saturated"] is None and saturated is not None and saturated <= fat + 0.5:  # above that is a data error; unknown is better than impossible
                known["saturated"] = saturated if fat in (0, known["fat"]) else saturated * known["fat"] / fat

    rows, zeroed = [], []
    for f in sorted(foods.values(), key=lambda f: f["name"].lower()):
        if has_no_fiber(f["category"], f["name"]):
            if f["fiber"]:
                raise SystemExit(f"ZERO_FIBER covers {f['name']!r}, but USDA has {f['fiber']} g; narrow the rule")
            if f["fiber"] is None:
                f["fiber"] = 0.0
                zeroed.append(f["name"])
        if f["saturated"] is None and f["fat"] == 0:
            f["saturated"] = 0.0
        rows.append([
            f["fdc_id"], f["name"], round(f["kcal"], 1), round(f["protein"], 2), round(max(f["carbs"] or 0.0, 0.0), 2), round(f["fat"], 2),  # carbs "by difference" can dip below 0
            names_bg.get(f["fdc_id"], ""), "" if f["fiber"] is None else round(f["fiber"], 2), "" if f["saturated"] is None else round(f["saturated"], 2),
            category_of(f["category"], f["name"]),
        ])
    return rows, zeroed


def main():
    names_bg = {}
    if OUT.exists():
        with OUT.open(encoding="utf-8") as f:
            names_bg = {r["fdc_id"]: r.get("name_bg") or "" for r in csv.DictReader(f)}
    rows, zeroed = build([read_foods(read_zip(url)) for url in SOURCES], names_bg)

    OUT.parent.mkdir(parents=True, exist_ok=True)
    with OUT.open("w", newline="", encoding="utf-8") as f:
        writer = csv.writer(f)
        writer.writerow(["fdc_id", "name", "kcal", "protein", "carbs", "fat", "name_bg", "fiber", "satfat", "category"])
        writer.writerows(rows)
    print("no fiber by ZERO_FIBER:", *zeroed, sep="\n  ", file=sys.stderr)
    print(f"wrote {len(rows)} foods to {OUT}, {len(zeroed)} with fiber set to 0 by ZERO_FIBER", file=sys.stderr)


if __name__ == "__main__":
    main()
