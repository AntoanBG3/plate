// Shared helpers for the tools that drive the running app (screens and motion-record).

// The app's base URL: the first argument if it looks like one, else GYM_URL, else the local dev server.
export function appUrl(arg) {
    return arg && /^https?:/.test(arg) ? arg : process.env.GYM_URL || "http://localhost:5130";
}

// Signs in through the login form as one of the demo accounts from seed-demo.sql.
export async function signIn(page, base, email = "demo@example.test") {
    await page.goto(`${base}/account/login`);
    await page.fill('input[name="email"]', email);
    await page.fill('input[name="password"]', "demo-password-123");
    await Promise.all([page.waitForURL(/\/today/), page.click('button[type="submit"]')]);
}
