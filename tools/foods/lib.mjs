// Shared helpers for the food data pipeline (dev only).
import fs from "node:fs";
import os from "node:os";
import path from "node:path";

export const here = path.dirname(new URL(import.meta.url).pathname);
export const raw = path.join(here, "raw");
export const repo = path.resolve(here, "../..");
/** The Bulgarian generic foods and dishes compiled from third-party tables: private, never committed (README "Food data"). */
export const dishesFile = path.join(repo, "data/bg-dishes.csv");
fs.mkdirSync(raw, { recursive: true });

export function openRouterKey() {
    if (process.env.OPENROUTER_API_KEY) {
        return process.env.OPENROUTER_API_KEY.trim();
    }
    const file = path.join(os.homedir(), ".config/plate/openrouter-key");
    if (!fs.existsSync(file)) {
        throw new Error(`No OpenRouter key: set OPENROUTER_API_KEY or save it to ${file}`);
    }
    return fs.readFileSync(file, "utf8").trim();
}

export const defaultModel = process.env.OPENROUTER_MODEL || "google/gemini-helium";
/** Reasoning effort, e.g. "max"; by default the lowest the model accepts. */
export const defaultEffort = process.env.OPENROUTER_EFFORT || undefined;

let catalog;
/** The model's catalog entry from OpenRouter (public endpoint), or undefined. Cached per process. */
async function modelInfo(model) {
    catalog ??= fetch("https://openrouter.ai/api/v1/models", { signal: AbortSignal.timeout(30000) })
        .then((r) => r.json()).then((j) => j.data).catch(() => []);
    return (await catalog).find((m) => m.id === model);
}

/** What this process's llm calls have used so far, as OpenRouter reports it. */
export const usage = { calls: 0, input: 0, output: 0, cost: 0 };

const announced = new Set();

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

/**
 * Calls an OpenRouter model with strict structured JSON output and returns the parsed result. Strict schemas need an
 * object at the root, so an array schema is wrapped as { items: [...] } and unwrapped again. Prints each model once,
 * before its first call.
 */
export async function llm({ model = defaultModel, effort = defaultEffort, system, prompt, schema, temperature = 0.1 }) {
    const key = openRouterKey();
    const wrapped = schema.type === "array";
    const rootSchema = wrapped ? { type: "object", properties: { items: schema }, required: ["items"], additionalProperties: false } : schema;
    const info = await modelInfo(model);
    const supports = new Set(info?.supported_parameters || []);
    const body = {
        model,
        messages: [...(system ? [{ role: "system", content: system }] : []), { role: "user", content: prompt }],
        response_format: { type: "json_schema", json_schema: { name: "result", strict: true, schema: strict(rootSchema) } },
        provider: { require_parameters: true },
    };
    if (supports.has("temperature")) body.temperature = temperature;
    const efforts = info?.reasoning?.supported_efforts;
    if (effort && !efforts?.includes(effort)) {
        throw new Error(`${model} does not accept reasoning effort "${effort}" (it takes: ${efforts?.join(", ") || "none"})`);
    }
    if (supports.has("reasoning") && efforts?.length) body.reasoning = { effort: effort || efforts.at(-1) };
    const using = `model: ${model}${body.reasoning ? `, effort ${body.reasoning.effort}` : ""}`;
    if (!announced.has(using)) {
        announced.add(using);
        console.log(using);
    }

    let lastError = "";
    for (let attempt = 1; attempt <= 5; attempt++) {
        let res;
        try {
            res = await fetch("https://openrouter.ai/api/v1/chat/completions", {
                method: "POST",
                signal: AbortSignal.timeout(600000), // high reasoning effort on a full batch can take minutes
                headers: { "content-type": "application/json", authorization: `Bearer ${key}`, "x-title": "Plate tools" },
                body: JSON.stringify(body),
            });
        } catch (e) {
            lastError = e.message; // timed out or the connection dropped
            await sleep(2000 * 2 ** attempt);
            continue;
        }
        if (res.status === 429 || res.status >= 500) {
            lastError = `${res.status} ${(await res.text()).slice(0, 200)}`;
            await sleep(2000 * 2 ** attempt);
            continue;
        }
        if (!res.ok) {
            throw new Error(`OpenRouter ${res.status}: ${(await res.text()).slice(0, 300)}`);
        }
        const json = await res.json();
        usage.calls++;
        usage.input += json.usage?.prompt_tokens ?? 0;
        usage.output += json.usage?.completion_tokens ?? 0;
        usage.cost += json.usage?.cost ?? 0;
        const text = json.choices?.[0]?.message?.content;
        if (!text) {
            lastError = `empty answer: ${JSON.stringify(json).slice(0, 200)}`;
            continue;
        }
        const parsed = JSON.parse(text);
        return wrapped ? parsed.items : parsed;
    }
    throw new Error(`OpenRouter kept failing (${model}): ${lastError}`);
}

/** A page of Open Food Facts' search API as JSON. Gives up after five tries, so a refused query doesn't loop forever. */
export async function searchOff(query) {
    const url = "https://search.openfoodfacts.org/search?" + query;
    for (let attempt = 1; ; attempt++) {
        const res = await fetch(url, { headers: { "User-Agent": "Plate/1.0 (personal food-database import)" } });
        if (res.ok) return res.json();
        await res.body?.cancel();
        if (attempt === 5) throw new Error(`Open Food Facts answered ${res.status} after five tries`);
        console.log(`${res.status}, retrying`);
        await sleep(5000);
    }
}

/** Makes a JSON schema strict-mode compatible: no extra properties, every property required. */
function strict(schema) {
    if (schema?.type === "object" || schema?.properties) {
        const properties = Object.fromEntries(Object.entries(schema.properties || {}).map(([k, v]) => [k, strict(v)]));
        return { ...schema, properties, required: Object.keys(properties), additionalProperties: false };
    }
    if (schema?.items) {
        return { ...schema, items: strict(schema.items) };
    }
    return schema;
}

export function csvField(v) {
    const s = v === null || v === undefined ? "" : String(v);
    return /[",\n]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s;
}

export function writeCsv(file, header, rows) {
    fs.writeFileSync(file, [header.join(","), ...rows.map((r) => header.map((h) => csvField(r[h])).join(","))].join("\n") + "\n");
}

export function readCsv(file) {
    const lines = fs.readFileSync(file, "utf8").split(/\r?\n/).filter(Boolean);
    const parse = (line) => {
        const out = [];
        let field = "";
        let quoted = false;
        for (let i = 0; i < line.length; i++) {
            const c = line[i];
            if (quoted) {
                if (c === '"' && line[i + 1] === '"') { field += '"'; i++; }
                else if (c === '"') { quoted = false; }
                else { field += c; }
            } else if (c === '"') { quoted = true; }
            else if (c === ",") { out.push(field); field = ""; }
            else { field += c; }
        }
        out.push(field);
        return out;
    };
    const header = parse(lines[0]);
    return lines.slice(1).map((l) => Object.fromEntries(parse(l).map((v, i) => [header[i], v])));
}

/** An EAN-8, EAN-13, UPC-A or GTIN-14 with the right check digit. */
export function validEan(code) {
    if (!/^\d{8}$|^\d{12,14}$/.test(code)) return false;
    const digits = code.split("").map(Number);
    const check = digits.pop();
    const sum = digits.reverse().reduce((s, d, i) => s + d * (i % 2 === 0 ? 3 : 1), 0);
    return (10 - (sum % 10)) % 10 === check;
}

/** A row is plausible when macros fit in 100 g and roughly explain the energy. */
export function plausible(r) {
    const k = +r.kcal, p = +r.protein, c = +r.carbs, f = +r.fat;
    if (![k, p, c, f].every((x) => Number.isFinite(x) && x >= 0)) return false;
    if (k > 900 || p + c + f > 100.5) return false;
    const fromMacros = 4 * p + 4 * c + 9 * f;
    // Alcohol and fibre make this loose; only reject wild mismatches.
    return k === 0 ? fromMacros < 5 : Math.abs(k - fromMacros) <= Math.max(40, 0.35 * k);
}

/** Runs fn over items with at most `limit` in flight; results keep the input order. */
export async function pool(items, limit, fn) {
    const out = new Array(items.length);
    let next = 0;
    await Promise.all(Array.from({ length: limit }, async () => {
        while (next < items.length) {
            const i = next++;
            out[i] = await fn(items[i], i);
        }
    }));
    return out;
}
