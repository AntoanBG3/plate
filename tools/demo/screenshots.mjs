// Takes the screenshots for the written part of the diploma from the running demo and saves them in diploma/screenshots:
// a phone of 390 x 844 px, the light theme, Bulgarian. A new screen is added to the list below, and all of them can be
// taken again after a change in how the app looks.
//
// Usage: bash tools/demo/run.sh, then in a second terminal: node tools/demo/screenshots.mjs [name...]
//   node tools/demo/screenshots.mjs               every screen
//   node tools/demo/screenshots.mjs measurements  only that one
//
// The browser is the one the browser tests use. If it is missing, run them once: dotnet test tests/Plate.E2E.Tests
import { existsSync, mkdirSync } from "node:fs";
import { createRequire } from "node:module";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const site = "http://localhost:5130";
const password = "DemoPlate2026!"; // of the demo accounts, as in run.sh
const root = join(dirname(fileURLToPath(import.meta.url)), "..", "..");
const folder = join(root, "diploma", "screenshots");

// Each screen: the account it is taken in, and the steps to it.
const screens = {
    "today": ["demo", (page) => page.goto("/today")],
    "workout": ["demo", startWorkout],
    "plates": ["demo", async (page) => {
        await startWorkout(page);
        await page.locator("[data-sheet-open=plates-sheet]:visible").first().tap();
        await page.locator("#plates-result [data-total]").waitFor();
    }],
    "food": ["demo", (page) => page.goto("/food")],
    "new-food": ["demo", async (page) => {
        await page.goto("/food/add?tab=manual&meal=Breakfast");
        await page.fill("#m-name", "Домашно сладко от ягоди");
        await page.locator("#m-category").selectOption({ label: "Сладости и снаксове" });
        for (const [field, value] of Object.entries({ kcal: "248", protein: "0.5", carbs: "61", fat: "0.1", grams: "30" })) {
            await page.fill(`#m-${field}`, value);
        }
    }],
    "recipe": ["demo", async (page) => {
        await page.goto("/food/add?tab=recent&meal=Dinner");
        await page.locator("a[href^='/food/recipes/']:not([href*='/new'])").first().tap();
        await page.waitForURL(/\/food\/recipes\/\d+/);
    }],
    "progress-weight": ["demo", (page) => page.goto("/progress")],
    "progress-training": ["demo", async (page) => {
        await page.goto("/progress");
        await page.locator("#exerciseId").selectOption({ label: "Лежанка" });
        await page.waitForURL(/exerciseId=/);
        await scrollTo(page, "#exerciseId");
    }],
    "measurements": ["demo", (page) => page.goto("/progress/measurements")],
    "measurement": ["demo", async (page) => {
        await page.goto("/progress/measurements");
        await page.locator("main .row-link:has(.row-sub)").first().tap(); // the last one with a waist
        await page.waitForURL(/\/measurements\/\d+/);
    }],
    "goal": ["demo", (page) => page.goto("/settings/goal")],
    "new-program": ["demo", async (page) => {
        await page.goto("/today");
        await page.locator("[data-new-program]").tap();
        await page.waitForURL(/\/train\/assigned\/\d+/);
    }],
    "program": ["trainer", openProgram],
    "program-people": ["trainer", async (page) => {
        await openProgram(page);
        await scrollTo(page, "input[type=email]");
    }],
};

async function startWorkout(page) {
    await page.goto("/today");
    await page.locator("form[action='/train/start'] button").first().tap();
    await page.waitForURL(/\/train\/sessions\/\d+/);
}

async function openProgram(page) {
    await page.goto("/train/programs");
    await page.locator("a[href^='/train/programs/']").first().tap();
    await page.waitForURL(/\/train\/programs\/\d+/);
}

/** Scrolls to the section an element is in, clear of the bar at the top. */
async function scrollTo(page, selector) {
    await page.locator(selector).first().evaluate((e) => {
        window.scrollTo(0, e.closest("section").getBoundingClientRect().top + window.scrollY - 60);
    });
}

const names = process.argv.slice(2);
const unknown = names.filter((name) => !(name in screens));
if (unknown.length > 0) {
    fail(`There is no screen called ${unknown.join(", ")}. The screens are: ${Object.keys(screens).join(", ")}`);
}

const playwright = ["Release", "Debug"]
    .map((build) => join(root, "tests", "Plate.E2E.Tests", "bin", build, "net10.0", ".playwright", "package"))
    .find(existsSync);
if (!playwright) {
    fail("The browser tests aren't built. Run: dotnet test tests/Plate.E2E.Tests");
}
await fetch(`${site}/account/login`).catch(() => fail("The demo isn't running. Start it with: bash tools/demo/run.sh"));

const { chromium } = createRequire(import.meta.url)(playwright);
// A date field shows its date in the language of the browser itself: the variable sets it on Linux, the flag on Windows.
const browser = await chromium.launch({ args: ["--lang=bg"], env: { ...process.env, LANGUAGE: "bg" } });
mkdirSync(folder, { recursive: true });
const pages = {};
for (const [name, [account, open]] of Object.entries(screens)) {
    if (names.length > 0 && !names.includes(name)) {
        continue;
    }
    const page = pages[account] ??= await signIn(account);
    await open(page);
    await page.evaluate(async () => {
        await document.fonts.ready;
        Object.values(window.Chart?.instances ?? {}).forEach((chart) => chart.update("none")); // drawn before the font came
    });
    await page.waitForTimeout(1000); // whatever still moves
    await page.screenshot({ path: join(folder, `${name}.png`) });
    console.log(`diploma/screenshots/${name}.png`);
    await discardWorkout(page);
}
await browser.close();

async function signIn(account) {
    const context = await browser.newContext({
        baseURL: site, viewport: { width: 390, height: 844 }, deviceScaleFactor: 2, isMobile: true, hasTouch: true,
        locale: "bg-BG", colorScheme: "light", reducedMotion: "reduce", serviceWorkers: "block",
    });
    // The app's own font instead of the computer's, so that the pictures look the same wherever they are taken.
    await context.route("**/css/tokens.css*", async (route) => {
        const response = await route.fetch();
        await route.fulfill({ response, body: `${await response.text()}\n:root { --font: "Fira Sans", sans-serif; --font-num: "Fira Sans", sans-serif; }` });
    });
    const page = await context.newPage();
    await page.goto("/account/login");
    await page.fill("#email", `${account}@plate.local`);
    await page.fill("#password", password);
    await Promise.all([page.waitForURL((url) => !url.pathname.startsWith("/account")), page.click("button[type=submit]")]);
    return page;
}

/** A workout started for a screenshot would otherwise stay open in the demo and show on the next screens. */
async function discardWorkout(page) {
    const workout = page.url().match(/\/train\/sessions\/\d+/)?.[0];
    if (workout) {
        await page.evaluate((path) => fetch(`${path}/delete`, { method: "POST", headers: { RequestVerificationToken: window.gymToken() } }), workout);
    }
}

function fail(message) {
    console.error(message);
    process.exit(1);
}
