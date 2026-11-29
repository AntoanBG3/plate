# Reproducing the 2026-11-05 audit

Read [the audit](../../docs/perf/2026-11-05-audit.md) for environment, limits, samples and interpretation. Source baseline `462ef11`; no fixes included. Every measurement program documents its one-command invocation at the top.

Use native arm64 on this Mac. The production Dockerfile publishes x64; do not time it under emulation. Start Docker Desktop, then:

```sh
bash tools/perf/setup.sh 730
```

This publishes existing sources, creates only local audit containers with bind mounts in `/private/tmp`, runs migrations and seeding, creates a disposable synthetic account, generates data and serves HTTPS at `localhost:5443`. Existing audit containers are refused. The generator date is anchored to `2026-11-05`; on another date update shared audit-date literals in the generator and HTTP harness and record the change. No real OpenRouter key is configured.

Change dataset size without touching production or development databases:

```sh
python3 tools/perf/generate.py --days 30 > /private/tmp/plate-perf-seed.sql
docker exec -i plate-perf-db psql -U gym -d gym_perf -v ON_ERROR_STOP=1 < /private/tmp/plate-perf-seed.sql
```

The generator refuses any database name other than `gym_perf`. Synthetic journey rows are replaced transactionally; shared seeded foods remain. Use `--days 730` for two years. CLI account creation is only for a fresh scratch database; `setup.sh` creates a fresh uniquely named bind directory to avoid stale synthetic accounts on a rerun.

Run timing commands separately, waiting for each to finish:

```sh
NODE_TLS_REJECT_UNAUTHORIZED=0 node tools/perf/http.mjs https://localhost:5443 tools/perf/results/local-730d.json
NODE_TLS_REJECT_UNAUTHORIZED=0 node tools/perf/http.mjs https://localhost:5443 tools/perf/results/ramp.json --ramp
python3 tools/perf/explain.py > tools/perf/results/explain.json
python3 tools/perf/startup.py > tools/perf/results/startup.json
python3 tools/perf/cold.py > tools/perf/results/cold.json
python3 tools/perf/summarize.py tools/perf/results/local-730d.json
```

HTTP defaults: five batches per c1/c5, 10 requests/batch; sets 5/batch. Ramp c1/5/10/20/40 on search. `cold.py` orchestrates five local app restarts. TLS verification is disabled only for the disposable loopback certificate; the HTTP script rejects remote hosts. Never point load tools at wizard.

Capture numbering immediately after the HTTP run, before reseeding:

```sh
python3 tools/perf/set-numbering.py tools/perf/results/local-730d.json > tools/perf/results/set-numbering-load.json
```

HTTP benchmarking adds sets and food rows. **Reseed 730 days before cold/browser measurement** to measure an ordinary eight-entry day. Do not run seeding, builds, GC diagnostics or tests alongside timing.

Browser development tool, pinned to the measured version:

```sh
npm install --cache /private/tmp/plate-perf-npm-cache --prefix /private/tmp/plate-perf-node playwright-core@1.64.1
```

Link `design-samples/tools/node_modules` to `/private/tmp/plate-perf-node/node_modules`, replacing only the existing dangling symlink. Then:

```sh
node design-samples/tools/perf-audit.mjs https://localhost:5443 > tools/perf/results/browser.json
```

Installed Chrome; five empty-cache contexts per 100/400 ms proxy delay, 390×844, 4× CPU, shared 1.5 MB/s decoded response schedule. The proxy reaches page AND worker traffic. Exact limitations are in the audit; these are not calibrated iPhone/mobile-radio measurements. Synthetic deploy changes only the worker cache suffix. Bootstrap cookies never enter output.

Resource and fault probes:

```sh
python3 tools/perf/resources.py after-load > tools/perf/results/memory-after-load.json
node tools/perf/client-probes.cjs > tools/perf/results/client-probes.json
python3 tools/perf/restore-drill-probe.py > tools/perf/results/2026-11-05-restore-drill.json
NODE_TLS_REJECT_UNAUTHORIZED=0 node tools/perf/http.mjs https://localhost:5443 tools/perf/results/duplicate-confirm.json --faults
```

Optional full-GC request, only after the workload ends:

```sh
dotnet tool install --tool-path /private/tmp/plate-perf-dotnet dotnet-gcdump --version 10.0.750501
docker exec plate-perf-app dotnet /tools/.store/dotnet-gcdump/10.0.750501/dotnet-gcdump/10.0.750501/tools/net8.0/any/dotnet-gcdump.dll collect --process-id 1 -o /tmp/perf.gcdump
python3 tools/perf/resources.py after-full-gc > tools/perf/results/memory-after-gc.json
```

Sample after the diagnostic process exits. Its 7.53 MiB dump remains in `tmpfs` until restart and cgroup memory includes it. No dumps or traces are committed. Audit `tmpfs` (64 MiB) differs from production (16 MiB) to fit diagnostics.

Native image footprint:

```sh
docker build -f tools/perf/runtime.Dockerfile -t plate-perf-arm64 /private/tmp/plate-perf-publish
docker image inspect plate-perf-arm64 --format '{{json .Size}}'
```

Production read-only aggregation and anonymous bounded probes:

```sh
python3 tools/perf/production-probe.py > tools/perf/results/2026-11-05-production.json
python3 tools/perf/public-probe.py > tools/perf/results/2026-11-05-public.json
```

The collector sets read-only and timeout PostgreSQL options and aggregates logs on wizard. No personal rows leave wizard. Do not use the feedback CLI here: startup can migrate or seed before dispatch. Public requests are sequential, anonymous and bounded; never a production load test.

Full check with elapsed time:

```sh
/usr/bin/time -p bash tools/check.sh
```

For five sequential elapsed-time samples instead:

```sh
python3 tools/perf/checks.py --runs 5
```

After measurement, remove only the disposable local audit containers:

```sh
docker rm -f plate-perf-app plate-perf-db
```

`startup.py`'s throwaway databases live in that isolated DB bind mount. Scratch files remain under `/private/tmp` for inspection. The audit image and scratch Node/.NET tools are dev artifacts, not app dependencies.
