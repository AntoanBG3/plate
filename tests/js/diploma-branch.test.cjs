const assert = require("node:assert/strict");
const { test } = require("node:test");
const { execFileSync } = require("node:child_process");

// Every push to main goes live, and the diploma version must not (docs/diploma/README.md). This file exists only on that
// branch: once it reaches main, or a pull request would take it there, the checks fail and nothing is published.
test("the diploma version stays out of main", () => {
    const { GITHUB_ACTIONS, GITHUB_BASE_REF, GITHUB_REF_NAME } = process.env;
    const target = GITHUB_ACTIONS
        ? GITHUB_BASE_REF || GITHUB_REF_NAME
        : execFileSync("git", ["branch", "--show-current"], { cwd: __dirname, encoding: "utf8" }).trim();
    assert.notEqual(target, "main", "This is the diploma version. Merge main into diploma, never the other way round.");
});
