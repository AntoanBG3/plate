// Takes the screenshots for the written part of the diploma from the running demo and saves them in diploma/screenshots:
// the light theme, Bulgarian, on a phone of 390 x 844 px unless the screen says otherwise. A new screen is added to the
// list below, and all of them can be taken again after a change in how the app looks.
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
let addedPasskey = null; // the admin's, removed at the end

const sizes = {
    phone: { viewport: { width: 390, height: 844 }, deviceScaleFactor: 2, isMobile: true, hasTouch: true },
    tablet: { viewport: { width: 820, height: 1180 }, deviceScaleFactor: 2, isMobile: true, hasTouch: true },
    computer: { viewport: { width: 1280, height: 800 }, deviceScaleFactor: 2 },
};

// Each screen: the account it is taken in, the steps to it, and the size when it isn't a phone.
const screens = {
    "today": ["demo", (page) => page.goto("/today")],
    "today-recommendation": ["student2", (page) => page.goto("/today")],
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
    "analysis": ["demo", (page) => page.goto("/progress/analysis")],
    "recommendations": ["demo", async (page) => {
        await page.goto("/progress/analysis");
        await scrollTo(page, "[data-recommendations]");
    }],
    "report": ["demo", (page) => page.goto("/progress/report")],
    "report-weight": ["demo", async (page) => {
        await page.goto("/progress/report");
        await scrollTo(page, "#report-weight-chart");
    }],
    "report-balance": ["demo", async (page) => {
        await page.goto("/progress/report");
        await scrollTo(page, "#balance-chart");
    }],
    "report-shares": ["demo", async (page) => {
        await page.goto("/progress/report");
        await scrollTo(page, "[data-off-target]");
    }],
    "report-months": ["demo", async (page) => {
        await page.goto("/progress/report");
        await page.locator("[data-grouping] label:has([value=Month])").tap();
        await scrollTo(page, "[data-groups]");
    }],
    "menu": ["demo", (page) => page.goto("/food/menu")],
    "food-category": ["demo", (page) => page.goto("/food/add?tab=search&meal=Dinner&category=Legumes")],
    "own-foods": ["demo", (page) => page.goto("/settings/foods")],
    "exercises": ["demo", (page) => page.goto("/settings/exercises")],
    "exercise-filter": ["demo", async (page) => {
        await page.goto("/train/templates");
        await page.locator("a[href^='/train/templates/']").first().tap();
        await page.waitForURL(/\/train\/templates\/\d+/);
        await page.goto(`${new URL(page.url()).pathname}/add-exercise`);
        await page.locator("[data-filter-by=muscle]").selectOption({ label: "Гръб" });
        await page.locator("[data-filter-by=equipment]").selectOption({ label: "Дъмбел" });
    }],
    "catalogue": ["demo", (page) => page.goto("/train/exercises")],
    "exercise": ["demo", (page) => openExercise(page, "Клек")],
    "cardio": ["demo", async (page) => {
        await page.goto("/train");
        await page.locator("form[action='/train/start']:not(:has([name=templateId])) button").first().tap();
        await page.waitForURL(/\/train\/sessions\/\d+/);
        const workout = new URL(page.url()).pathname;
        await openExercise(page, "Бягане");
        const id = page.url().match(/\d+$/)[0];
        await page.goto(workout);
        await page.evaluate(([to, exerciseId]) => fetch(to, {
            method: "POST", headers: { RequestVerificationToken: window.gymToken() }, body: new URLSearchParams({ exerciseId, requestId: crypto.randomUUID() }),
        }), [`${workout}/exercises`, id]);
        await page.goto(workout);
    }],
    "history": ["demo", async (page) => {
        await page.goto("/train/history?sort=Longest");
    }],
    "workout-calories": ["demo", async (page) => {
        await page.goto("/train/history");
        await page.goto(await page.locator("main a[href$='/summary']").nth(1).getAttribute("href")); // the last run, before yesterday's workout
    }],
    "new-exercise": ["demo", async (page) => {
        await page.goto("/settings/exercises/new");
        await page.fill("#name", "Бутане на шейна");
        await page.locator("#category").selectOption({ label: "Кардио" });
        await page.fill("#description", "Хвани дръжките с изпънати ръце и бутай с къси, бързи крачки. Дръж гърба прав.");
    }],
    "new-program": ["demo", async (page) => {
        await page.goto("/today");
        await page.locator("[data-new-program]").tap();
        await page.waitForURL(/\/train\/assigned\/\d+/);
    }],
    "comments": ["demo", async (page) => {
        await page.goto("/train");
        await page.locator("a[href^='/train/assigned/']", { hasText: "Горна и долна част" }).tap();
        await page.waitForURL(/\/train\/assigned\/\d+/);
    }],
    "trainer-request": ["student2", (page) => page.goto("/settings/trainer")],
    "programs": ["trainer", (page) => page.goto("/train/programs")],
    "program": ["trainer", openProgram],
    "program-people": ["trainer", async (page) => {
        await openProgram(page);
        await scrollTo(page, "input[type=email]");
    }],
    "users": ["admin", async (page) => {
        await unlockAdmin(page);
        await page.goto("/admin/users");
    }],
    "user": ["admin", async (page) => {
        await unlockAdmin(page);
        await page.goto("/admin/users");
        await page.locator(".feedback-item", { hasText: "student2@plate.local" }).locator("a").click();
        await page.waitForURL(/\/admin\/users\/.+/);
    }],
    "admin-exercises": ["admin", async (page) => {
        await unlockAdmin(page);
        await page.goto("/admin/exercises");
    }],
    "admin-exercise": ["admin", async (page) => {
        await unlockAdmin(page);
        await page.goto("/admin/exercises");
        await page.locator("#shared-exercises").getByText("Лежанка", { exact: true }).tap();
        await page.waitForURL(/\/admin\/exercises\/\d+/);
    }],
    "admin-foods": ["admin", async (page) => {
        await unlockAdmin(page);
        await page.goto("/admin/foods?q=леща");
    }],
    "admin-food": ["admin", async (page) => {
        await unlockAdmin(page);
        await page.goto("/admin/foods?q=леща");
        await page.getByText("Леща, суха", { exact: true }).tap();
        await page.waitForURL(/\/admin\/foods\/\d+/);
    }],
    "today-tablet": ["demo", (page) => page.goto("/today"), "tablet"],
    "progress-tablet": ["demo", (page) => page.goto("/progress"), "tablet"],
    "today-computer": ["demo", (page) => page.goto("/today"), "computer"],
    "food-computer": ["demo", (page) => page.goto("/food"), "computer"],
    "report-computer": ["demo", (page) => page.goto("/progress/report"), "computer"],
};

async function startWorkout(page) {
    await page.goto("/today");
    await page.locator("form[action='/train/start'] button").first().tap();
    await page.waitForURL(/\/train\/sessions\/\d+/);
}

async function openExercise(page, name) {
    await page.goto("/train/exercises");
    await page.getByText(name, { exact: true }).tap();
    await page.waitForURL(/\/train\/exercises\/\d+/);
}

async function openProgram(page) {
    await page.goto("/train/programs");
    await page.locator("a[href^='/train/programs/']", { hasText: "Горна и долна част" }).tap();
    await page.waitForURL(/\/train\/programs\/\d+/);
}

/** The admin area opens only with a passkey: a virtual one is added to the account and removed after the pictures. */
async function unlockAdmin(page) {
    await page.goto("/admin");
    if (!page.url().includes("/admin/unlock")) {
        return;
    }
    const devtools = await page.context().newCDPSession(page);
    await devtools.send("WebAuthn.enable");
    await devtools.send("WebAuthn.addVirtualAuthenticator", {
        options: {
            protocol: "ctap2", transport: "internal", hasResidentKey: true, hasUserVerification: true, isUserVerified: true,
            automaticPresenceSimulation: true,
        },
    });
    await page.goto("/settings/security");
    const before = await passkeys(page);
    await page.locator("[data-module=passkey-add]").click();
    await page.locator("#passkeys form").nth(before.length).waitFor();
    addedPasskey = (await passkeys(page)).find((path) => !before.includes(path));
    await page.goto("/admin/unlock");
    await page.locator("[data-module=passkey-unlock]").click();
    await page.waitForURL((url) => url.pathname.startsWith("/admin") && url.pathname !== "/admin/unlock");
}

const passkeys = (page) => page.locator("#passkeys form").evaluateAll((forms) => forms.map((form) => form.getAttribute("action")));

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
for (const [name, [account, open, size = "phone"]] of Object.entries(screens)) {
    if (names.length > 0 && !names.includes(name)) {
        continue;
    }
    const page = pages[`${account} ${size}`] ??= await signIn(account, sizes[size]);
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
if (addedPasskey) {
    await post(pages["admin phone"], addedPasskey);
}
await browser.close();

async function signIn(account, size) {
    const context = await browser.newContext({
        ...size, baseURL: site, locale: "bg-BG", colorScheme: "light", reducedMotion: "reduce", serviceWorkers: "block",
    });
    // The app's own font instead of the computer's, so that the pictures look the same wherever they are taken.
    await context.route("**/css/tokens.css*", async (route) => {
        const response = await route.fetch();
        await route.fulfill({ response, body: `${await response.text()}\n:root { --font: "Fira Sans", sans-serif; --font-num: "Fira Sans", sans-serif; }` });
    });
    const page = await context.newPage();
    page.on("response", (response) => {
        if (response.request().isNavigationRequest() && response.status() >= 400) {
            fail(`${response.url()} answered ${response.status()}`); // rather than a picture of the error
        }
    });
    await page.goto("/account/login");
    await page.fill("#email", `${account}@plate.local`);
    await page.fill("#password", password);
    await Promise.all([page.waitForURL((url) => !url.pathname.startsWith("/account")), page.click("button[type=submit]")]);
    return page;
}

/** A workout started for a screenshot would otherwise stay open in the demo and show on the next screens. */
async function discardWorkout(page) {
    const workout = page.url().match(/\/train\/sessions\/\d+$/)?.[0]; // not a summary, which is of a finished one
    if (workout) {
        await post(page, `${workout}/delete`);
    }
}

async function post(page, path) {
    await page.evaluate((to) => fetch(to, { method: "POST", headers: { RequestVerificationToken: window.gymToken() } }), path);
}

function fail(message) {
    console.error(message);
    process.exit(1);
}
