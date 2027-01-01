# Phase 1 of the January backlog

Work in this order. Each step has its own tests and commit. Keep the existing English and Bulgarian flows usable at 320 and 390 px.

1. **Upload privacy (#175).** Check the container structure and remove metadata from JPEG, PNG and WebP once on the server, before storage or forwarding. Cover all three entry points with real image fixtures, truncated inputs and an upload without JavaScript. Keep the existing byte limits and the browser resize step.
2. **Exercise loads (#160).** Pin the calculation rules in Core tests first. Snapshot exercise rules and the applicable weigh-in when starting a session. Backfill existing sessions with their historical weigh-in and the seeded counting rules. Treat a missing right-side count as equal to the left. Separate typed weight for guidance from effective load for estimates and volume. Carry right-side reps through edits, drafts, offline replay, history and export. Check seeded exercises, custom exercises, settings and a past report across the migration.
3. **Feature switches (#172).** Migrate all combinations of the three existing preferences into one flags field, with a reversible migration. Keep the current controls working, preserve unrelated choices on saves and test export and server-rendered visibility. Leave Train in the tab bar. Add switches for new features as they land.
4. **Food days (#169).** Store per-account notes and incomplete days, with export and deletion coverage. Apply exclusions consistently to new calculations, preserving saved estimates and targets. Add the day notes switch. Check missing-day counts, reports and account isolation.
5. **Multiple food entries (#169).** Add selection, totals, move, copy and delete with one Undo for the deletion. Check ownership of the entire selection, future dates, retries and navigation.
6. **Recipe splitting (#169).** Preview changes against the current recipe, scale ingredients by cooked or raw weight and replace the entry atomically. Check food links, retries and one-step Undo.

Run the affected Web and browser tests one class at a time where needed, plus Core and client tests. Review migrations, offline compatibility, translations and the complete diff before opening the pull request. Leave the full Web and browser suites to CI. Record any physical-device checks still outstanding.
