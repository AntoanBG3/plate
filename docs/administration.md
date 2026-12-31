# Administration

[Plate](../README.md) · [Documentation](../README.md#documentation)

For a [standalone install](self-hosting.md), run the commands from the directory with `compose.yaml`. Replace `ssh wizard docker exec plate-app` or `ssh -t wizard docker exec -it plate-app` with `docker compose exec app`. Web administration needs separate Cloudflare Access configuration.

The examples use SSH to the production host, `wizard`. On the Docker host itself, drop `ssh wizard` or `ssh -t wizard`. Run the commands against the instance you intend to change.

## Users and invites

Public registration is disabled and Plate never sends email. Accounts are created either through single-use invite links (created in **Admin → Invites** or via CLI) or directly with `create-user`:

```sh
ssh wizard docker exec plate-app dotnet Plate.Web.dll invite create --note "Ivan from the gym" --expires 7d
ssh wizard docker exec plate-app dotnet Plate.Web.dll invite list --all
ssh wizard docker exec plate-app dotnet Plate.Web.dll invite revoke <id>
```

Invite links (`https://plate.peychev.uk/join/<token>`) are shown once (only a SHA-256 hash is stored), expire in 1–30 days (default 7), and cap at 5 open invites at a time. Each redemption is audited and sends a Telegram alert when configured.

Account management over SSH:

```sh
ssh -t wizard docker exec -it plate-app dotnet Plate.Web.dll create-user --email alex@example.com --name "Alex"
ssh -t wizard docker exec -it plate-app dotnet Plate.Web.dll reset-password --email alex@example.com
ssh -t wizard docker exec -it plate-app dotnet Plate.Web.dll delete-user --email alex@example.com
```

- Passwords require at least 12 characters. Five failed attempts lock the account for 15 minutes, alongside per-IP (10 / 5 min) and global (30 / 15 min) login rate limits. Failed attempts log under `Failed sign-in`.
- `reset-password` (over SSH, required for `Dev` accounts) and single-use 24-hour reset links from **Admin → Users** (for non-`Dev` accounts) clear lockouts and rotate the security stamp (signing out all sessions); existing passkeys remain valid. Reset links show the account's email so users who forgot both username and password can recover their account without email infrastructure.
- **Admin → Users → Edit or delete** changes the name and email of a non-`Dev` account, or deletes it like `delete-user`, after its email is typed again.
- `delete-user` prompts to re-enter the email (or accepts `--yes`), refuses to remove the last `Dev` account, deletes all user-owned rows, and preserves shared foods and audit logs.
- On first sign-in, accounts land on `/welcome` for the setup chat (or plain form if AI onboarding is off); it can be re-run later from **Settings**.
- Users can register Face ID / Touch ID passkeys under **Settings → Sign-in & security**.

## Admin

The web admin area at `/admin` (**Settings → Admin**) has five tabs: **Inbox** (reports, meals rated down and errors that wait for an answer, answered there with Undo), **Food** (corrections to shared foods, parse runs, which can be read again with today's models, suggested foods that get swapped, label scans), **People** (accounts, one-time password reset links for non-`Dev` accounts, invites), **AI** (spending, models with their correction rates, also before and after a change, reasoning effort, trying a model on saved meals, the key) and **System** (use of the app, open errors and those new in the running version, outside services, What's new entries, the audit log, Lock now). On a wide screen, what you open stands beside its list. Accounts without the `Dev` role receive `404`.

Access requires all three layers:

1. **`Dev` role** (CLI only):

```sh
ssh wizard docker exec plate-app dotnet Plate.Web.dll role grant dev --email you@example.com
ssh wizard docker exec plate-app dotnet Plate.Web.dll role list
```

   A grant applies to active sessions within 5 minutes (or immediately on sign-in); `role revoke dev` closes access immediately.

2. **Cloudflare Access on `/admin`:** Create a self-hosted Access application in Zero Trust for hostname `plate.peychev.uk`, path `admin`, one-month session duration, allowing only your email with One-time PIN login. Add the team domain and Application Audience (AUD) tag to `~/docker/plate/docker/.env`:

```sh
CF_ACCESS_TEAM_DOMAIN=<team>.cloudflareaccess.com
CF_ACCESS_AUD=<aud-tag>
```

   Restart with `docker compose -f docker/docker-compose.yml up -d`. Plate validates `Cf-Access-Jwt-Assertion` itself and disables `/admin` in Production until both variables are set. Verify that `curl -sI https://plate.peychev.uk/admin` redirects to Cloudflare Access.

3. **Passkey unlock:** `/admin/unlock` requires user-verified Face ID / Touch ID from one of your account's passkeys. **Admin** in the top bar of Settings asks for it at the tap. The unlock lasts 12 hours after the last admin page (7 days maximum), sends a Telegram notice, and ends on Lock now, log out, or password change. Changing the key, reset links, account changes, invites and downloads ask for a passkey again unless one was used in the last 10 minutes. If the Cloudflare Access login does not return to the installed home-screen app on iOS, open `https://plate.peychev.uk/admin` in Safari.

## AI models, label photos and voice input

Save an [OpenRouter](https://openrouter.ai/keys) API key in `/admin/ai` (stored encrypted via Data Protection, shared across accounts) or set `OPENROUTER_API_KEY` in `docker/.env`. Each AI task has its own model (and reasoning effort for chat tasks):

- **Food parser (`parser`):** Extracts foods, amounts, and preparation from text (default `meta/muse-ember` or `OPENROUTER_MODEL`). Also used for shortening matched food names.
- **Food matcher (`matcher`):** OpenRouter decision model choosing among shortlisted database foods (default `google/gemini-decision-2`; `off` leaves the deterministic database ranking; `docker logs plate-app | grep "Food matcher "`).
- **Food estimator (`estimator`):** Estimates per-100 g values for unmatched items using the closest database rows as reference (default `google/gemini-helium`; `off` keeps the parser's own guesses; `docker logs plate-app | grep "Food estimator"`).
- **Setup chat (`onboarding`) & Weekly summary (`weekly`):** Chat models for `/welcome` and the Monday summary on Today (defaults `google/gemini-helium` and `openai/gpt-6-luna`; `off` leaves the plain form or disables summaries).
- **Label reader (`label`):** Vision model transcribing up to three nutrition-label photos into the manual food form (default `google/gemini-helium`; `off` hides the feature). Labels per 100 ml create ml-based foods. Photos are retained for 30 days (inspectable in **Admin → Labels** or `feedback labels --edited`) and scan metadata for 180 days. Re-render the bundled test sample with `tools/labels/make-sample.sh`.
- **Meal photos (`photo`):** Vision model naming the foods on a photo of a meal and judging their grams, for the same review as typed text (default `google/gemini-helium`; `off` hides the button). Photos are never stored. `ai test photo` checks that a model takes pictures, not how well it judges a plate.
- **Voice input (`transcriber`):** Speech-to-text model behind the microphone on the Type tab (default `microsoft/mai-transcribe-2.5`, $0.10 an hour of audio; `off` hides the microphone). The browser sends up to a minute of 16 kHz mono WAV; recordings are never stored. The picker lists every OpenRouter speech-to-text model with its price per minute of audio (or per million tokens); pick one that lists Bulgarian.

Manage AI settings and audit logs from the CLI:

```sh
ssh wizard docker exec plate-app dotnet Plate.Web.dll ai show
ssh -t wizard docker exec -it plate-app dotnet Plate.Web.dll ai set-key
ssh wizard docker exec plate-app dotnet Plate.Web.dll ai set-model matcher off
ssh wizard docker exec plate-app dotnet Plate.Web.dll ai set-model label google/gemini-helium
ssh wizard docker exec plate-app dotnet Plate.Web.dll ai set-effort parser low
ssh wizard docker exec plate-app dotnet Plate.Web.dll ai test
ssh wizard docker exec plate-app dotnet Plate.Web.dll ai test label
ssh wizard docker exec plate-app dotnet Plate.Web.dll ai test photo
ssh wizard docker exec plate-app dotnet Plate.Web.dll ai test transcriber
ssh wizard docker exec plate-app dotnet Plate.Web.dll admin audit --since 30d
```

`ai set-key` reads the key from stdin (never as a CLI argument) to keep it out of shell history and process listings.

## Feedback

Users can submit reports and screenshots from **Settings → Send feedback**, rate food parsing on **Check foods**, and trigger contextual "Report" links on barcode results, progression suggestions, maintenance estimates, and AI food entries. Unhandled server and browser errors are recorded automatically.

```sh
ssh wizard docker exec plate-app dotnet Plate.Web.dll feedback digest
ssh wizard docker exec plate-app dotnet Plate.Web.dll feedback show 12
ssh wizard docker exec plate-app dotnet Plate.Web.dll feedback status 12 fixed --reply "Fixed, thanks." --version abc1234
```

See [docs/feedback-triage.md](feedback-triage.md) for the complete triage workflow. When `TELEGRAM_BOT_TOKEN` and `TELEGRAM_CHAT_ID` are set, new reports and new error fingerprints send a brief Telegram alert (ID, reporter name, kind, area, and first 80 characters only).

## CLI reference

All commands run via `dotnet Plate.Web.dll <command>` (locally: `dotnet run --project src/Plate.Web -- <command>`; on wizard: `ssh wizard docker exec plate-app dotnet Plate.Web.dll <command>`). CLI logs go to stderr so stdout can be piped.

| Command | Summary |
|---|---|
| `create-user --email <email> --name <name>` | Create an account (reads password from prompt or stdin) |
| `reset-password --email <email>` | Set a new password, clear lockouts, sign out sessions |
| `delete-user --email <email> [--yes]` | Permanently delete an account and all its owned data |
| `invite create\|list\|revoke` | Create (`--note`, `--expires 7d`), list (`--all`), or revoke single-use invite links |
| `role grant\|revoke dev --email <email>` / `role list` | Manage the `Dev` admin role |
| `ai show\|set-model\|set-effort\|set-key\|clear-key\|test [label\|photo\|transcriber]` | Inspect, configure, and test the OpenRouter key, models, and reasoning effort |
| `admin audit [--since 30d] [--json]` | View the admin audit log |
| `admin totals [--days 30] [--json]` | Show the anonymous daily totals |
| `admin fill-categories` | Get the category of products scanned before foods had one |
| `admin refresh-barcode <code>` | Fetch a scanned product from Open Food Facts again |
| `admin warm-names` | Translate the food names that have no Bulgarian or English one yet |
| `feedback digest\|list\|show\|attachment\|status` | Read and respond to user feedback reports and screenshots |
| `feedback swaps` | List suggested foods that were saved as another one, the most frequent first |
| `feedback parses\|eval\|parsebench\|matchbench\|pilot` | Inspect parse runs, replay evaluations, and run parser/matcher/pilot benchmarks |
| `feedback labels\|label\|label-photo` | Inspect label-photo scans and extract stored photos |
| `feedback errors` | List recorded server and browser error groups |
| `feedback changelog add\|list\|remove` | Manage What's new announcements shown on Today |

Running the CLI inside `plate-app` spawns a second .NET process sharing the 256 MB memory limit. If `docker stats plate-app` shows memory close to the cap, run a one-off container instead:

```sh
ssh wizard "cd ~/docker/plate && docker compose -f docker/docker-compose.yml run --rm --no-deps app feedback digest"
```
