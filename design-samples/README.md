# Scripts for the running app (dev only)

They drive the local dev app in Google Chrome through `playwright-core`; nothing here is served, precached or copied into the Docker image. The design prototypes this folder was made for are in its history, up to 34f6f99.

- `tools/seed-demo.sql`: demo data for the local dev database, which the other scripts need.
- `tools/screens.mjs <outDir> [light,dark]`: screenshots of every app screen.
- `tools/motion-record.mjs <outDir>`: a tour video, slowed frame strips and animation timelines.
- `tools/perf-audit.mjs <url>`: the browser performance audit (see `tools/perf/README.md`).

Each script's first lines say how to run it.
