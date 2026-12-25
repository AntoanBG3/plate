# Performance plan of 2026-11-05: what is still open

The other items (P1 to P14 and P17) are merged and deployed or were replaced by smaller changes. The full plan and the audit behind it are in this file's history, up to 34f6f99.

- **P15** is open.
- **P16:** `tools/restore-drill.sh nightly --app` brought the app back from the nightly snapshot on 2026-11-22. The SMART checks and moving off the failing SSD are Antoan's.

## Open items

### P15: Serialize numbering for distinct simultaneous sets

The 2026-11-05 audit found this: the local c5 workload created 56 distinct ClientId rows but only 36 distinct set numbers, in five duplicate-number groups; all requests succeeded. This is artificial simultaneous-device traffic, not a claim that the serial phone queue loses sets.

**Change and proof:** serialize number/slot allocation per owned session exercise within the write transaction, while retaining ClientId duplicate success and soft-deleted replay behavior. A row lock is an option to evaluate; do not add a uniqueness constraint until working/warmup/deleted-slot semantics are proven. Five repeated parallel batches must store every distinct ClientId once with noncolliding numbers; sequential and repeated-ID controls must remain identical. Target zero numbering collisions, not an unmeasured speed gain.

**Scope / risk / rollback:** M, high risk within the set-write path; small blast radius per exercise, medium overall because gym logging is critical. Revert locking code independently, no client storage/key changes. If a later design adds an index, its migration needs a separate reviewed rollback. Preserve existing pending ClientIds.

**Tests / extra care / dependencies:** concurrent distinct and identical IDs, working/warmup separation, ownership rejection, deleted replay, slot growth/reload and transaction cancellation. Prove failure against baseline first. Extra care: client storage compatibility and history; model-snapshot checks if a schema change is chosen. SPEC 8 should clarify concurrent allocation if its guarantee is documented; no product behavior change intended. Independent of P1, no Antoan action beyond ordinary review/device check.

### P16: Prove recovery and move state off the failing boot SSD

SPEC 10 identifies the boot SSD as failing, and actual DB/keys mounts live on the root filesystem. The audit confirms 176 GiB root and 368 GiB HDD free; it does not measure current SMART health, nightly/PC-copy freshness or restore fidelity. Space headroom does not settle device reliability.

**Change and proof:** first inspect device and backup evidence using the exact checks below. Exercise a real archive restore and confirm DB schema, owner counts, Data Protection keys and app login in an isolated target. If failing-device status is confirmed, schedule an independently reviewed storage migration/replacement with a frozen-write window, final consistent dump and complete verification before reopening the app. Keep the last verified source copy untouched until verification. This item reduces recovery uncertainty and hardware exposure; it has no credible millisecond gain.

**Scope / risk / rollback:** L, high blast radius to the whole server and all user data; Antoan-led maintenance, not an automated code PR. Identify physical device/mount paths first. Rollback points to the preserved source stack and verified dump/keys; never roll back to a writable stale DB after accepting new writes without reconciling them.

**Tests / extra care / dependencies:** isolated restored login, cross-account isolation, representative historical food/workout/target equality, keys decryptability, valid backups after cutover, HDD and PC copies; exact table counts alone do not prove values. All persistent state, history and recovery care applies. SPEC/README update only when actual paths/process change. Needs sudo/device access and explicit write/cutover authorization.

## Procedures for Antoan

App CLI calls are not read-only: startup runs migrations, seeds and fixups before the command.

### Device, backup and recovery

1. On wizard, identify the physical boot device before the sudo health command. The audit places /boot and /boot/efi on sda; root is LVM and its physical backing device was not inventoried. Verify device identity on the host:

   ```bash
   lsblk -o NAME,PATH,MODEL,SERIAL,SIZE,FSTYPE,MOUNTPOINTS
   findmnt -no SOURCE,TARGET /
   sudo smartctl -x /dev/sda
   ```

   Use `/dev/sda` only if that inventory confirms it is the boot SSD. `smartctl` may need installing by Antoan; do not guess another device or install with sudo automatically. Keep serials/diagnostic logs locally if sharing only conclusions.

2. Check backup syntax without exposing contents:

   ```bash
   sudo bash -n /usr/local/bin/homeserver-backup
   sudo less /usr/local/bin/homeserver-backup
   ```

   `sudo less` shows the script for Antoan's local inspection without editing it. Verify the actual `pg_dump -Fc`, archive validation, exclusion of live `plate/db/`, 14-day retention, failure alert and PC pull. Do not paste the script or Telegram/OpenRouter credentials into chat. Verify newest successful HDD and PC snapshot timestamps at their actual configured paths; paths were not read in this audit, so no fabricated `ls` command is supplied.

3. After authorizing a throwaway restore that creates a container and temporary data:

   ```bash
   cd ~/docker/plate
   tools/restore-drill.sh nightly
   ```

   Preserve DB dump and Data Protection keys together and use a fresh isolated target, never overwrite the live DB for a drill. Storage relocation/retention deletion requires its own exact reviewed paths and commands after P16 inspection.

### Cloudflare

Inspect the Cache Rules/browser-origin TTL that match `/sw.js`. The audit saw `max-age=14400` and edge revalidation, not a proven stale installed worker. On the next ordinary deploy compare the old/new worker body version and phone's active version. Change rules only if this proves a stale update; record the previous rule and restore it to roll back. No automatic dashboard modification or requested change is part of this plan.

### iPhone and next deploy

Enable iPhone Safari → Advanced → Web Inspector, connect/trust the Mac, then select the installed Plate app from Mac Safari's Develop menu. Note phone/iOS version, viewport, Low Power Mode, app version and network. Record five warm Today→Train→Food→Progress cycles on gym mobile data, then five food text/search/cached-barcode/repeat journeys as appropriate. Keep HAR/cookies/food bodies locally; return only route/stage timings, bytes/request counts, long tasks and Server-Timing aggregates. A paid parse/label is Antoan's deliberate action, not required audit load.

With synced queues, observe the next normal deploy's first PWA launch and worker update. Do not clear website data/uninstall while pending work exists. Verify a planned offline set survives close/reopen/reconnect exactly once; separately check latest-tab intent and camera close during late permission/device acquisition. Cold install belongs on an expendable local/staging installation. For deploy interruption, collect one sequential anonymous login request/second before/during/after an already authorized replacement and correlate version/container timestamps; do not schedule a disruptive deploy just to measure it.
