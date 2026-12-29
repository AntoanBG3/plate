// tools/foods/lib.mjs is what the food and translation scripts call a model through: it says which one before it spends.
const assert = require("node:assert/strict");
const { test } = require("node:test");
const path = require("node:path");
const { pathToFileURL } = require("node:url");

test("the scripts print the model they use, once, before the first call", async (t) => {
    delete process.env.OPENROUTER_MODEL;
    delete process.env.OPENROUTER_EFFORT;
    process.env.OPENROUTER_API_KEY = "test-key";
    const events = [];
    t.mock.method(console, "log", (line) => events.push(line));
    t.mock.method(globalThis, "fetch", async (url, options) => {
        if (String(url).endsWith("/models")) {
            return Response.json({ data: [{ id: "google/gemini-helium", supported_parameters: ["reasoning"], reasoning: { supported_efforts: ["high", "minimal"] } }] });
        }
        events.push(`call ${JSON.parse(options.body).model}`);
        return Response.json({ choices: [{ message: { content: '{"items":[]}' } }] });
    });

    const { llm } = await import(pathToFileURL(path.resolve(__dirname, "../../tools/foods/lib.mjs")).href);
    const ask = (model) => llm({ model, prompt: "x", schema: { type: "array", items: { type: "string" } } });
    await ask();
    await ask();
    await ask("openai/other");

    assert.deepEqual(events, [
        "model: google/gemini-helium, effort minimal", "call google/gemini-helium", "call google/gemini-helium",
        "model: openai/other", "call openai/other",
    ]);
});
