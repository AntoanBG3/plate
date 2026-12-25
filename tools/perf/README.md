# Performance stack and probes

`deploy-probe.mjs` measures how long the site is unavailable during a deploy; its first lines have the options. The rest runs the app against a synthetic database on this Mac. Never point the load scripts at wizard.

Start Docker Desktop, then create the stack with two years of data for five accounts:

```sh
bash tools/perf/setup.sh 730
```

It publishes the current source, starts `plate-perf-db` and `plate-perf-app` with their files under `/private/tmp`, and serves HTTPS at `localhost:5443`. It refuses to run while containers with those names exist. The data ends on 2026-11-05 (the date is in `generate.py`), and no OpenRouter key is set.

Search and parse timings alone and with five callers:

```sh
NODE_TLS_REJECT_UNAUTHORIZED=0 node tools/perf/concurrency.mjs
```

Browser timings, with `playwright-core` installed in `design-samples/tools`:

```sh
node design-samples/tools/perf-audit.mjs https://localhost:5443 > /private/tmp/plate-browser.json
```

Another amount of data; `generate.py` refuses any database but `gym_perf`:

```sh
python3 tools/perf/generate.py --days 30 | docker exec -i plate-perf-db psql -U gym -d gym_perf -v ON_ERROR_STOP=1
```

Don't run builds, seeding or tests while timing. Afterwards:

```sh
docker rm -f plate-perf-app plate-perf-db
```

The 2026-11-05 audit's own scripts, results and write-up are in this folder's history, up to 34f6f99.
