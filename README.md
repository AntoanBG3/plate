<p align="center">
  <img src="src/Plate.Web/wwwroot/icons/icon-192.png" width="88" height="88" alt="Plate logo">
</p>

<h1 align="center">Plate</h1>

<p align="center">
  <strong>Self-hosted training and nutrition</strong><br>
  Log sets, track meals, and see your calorie targets adapt to your weight trend.
</p>

<p align="center">
  <a href="https://github.com/AntoanBG3/plate/actions/workflows/ci.yml"><img alt="Build and test status" src="https://github.com/AntoanBG3/plate/actions/workflows/ci.yml/badge.svg?branch=main"></a>
  <a href="LICENSE"><img alt="MIT licence" src="https://img.shields.io/badge/license-MIT-ff6a2b"></a>
  <a href="docs/development.md#architecture-and-stack"><img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4"></a>
</p>

<p align="center">
  <a href="https://antoanbg3.github.io/plate/"><strong>Try the live demo</strong></a> ·
  <a href="#quickstart">Quickstart</a> ·
  <a href="#plate-in-action">Screenshots</a> ·
  <a href="#self-hosting">Hosting</a> ·
  <a href="#documentation">Docs</a>
</p>

![Plate in dark mode on three phones showing a workout, today's remaining calories and protein, and a meal log](docs/images/plate.png)

Plate puts your next workout, remaining calories, and weight trend on one screen. Install it on your phone or use it in a browser. The interface is available in English and Bulgarian, with light and dark themes.

- **Training** · Pick a two-, three-, or four-day plan, build a template, or start an empty workout. Plate uses your last session with matching load settings to suggest the next weight and reps. Log both sides separately, count dumbbells per hand or together, and track assistance on pull-ups and dips.
- **Nutrition** · Type a meal, scan a barcode, or reuse a recipe. Split a recipe into ingredients, move or copy several entries at once, and mark partial days to leave them out of your averages.
- **Progress** · Compare strength, weekly sets per muscle, bodyweight, and food intake. Past days keep the targets you had at the time. Choose which features appear under Settings → Features.
- **Your server** · Create separate accounts by invitation, sign in with a password or passkey, and export your data as CSV files.

[Try the interactive demo](https://antoanbg3.github.io/plate/) without an account. Log a set, change a serving and watch your totals update. This browser-only preview uses sample data and resets on reload.

## Quickstart

Use Docker with Compose, OpenSSL and a shell on a machine that runs Linux AMD64 containers. No domain, registry login or API key is required.

```sh
base=https://github.com/AntoanBG3/plate/releases/latest/download
curl -fLO "$base/plate-linux-amd64.tar.gz"
curl -fLO "$base/SHA256SUMS"
sha256sum -c SHA256SUMS && tar xzf plate-linux-amd64.tar.gz
cd plate-self-host
./setup.sh
```

Already have the source? Run `cd self-host && ./setup.sh` from the checkout instead. The script builds the image locally when there is no release archive.

Once [localhost:8188/health](http://localhost:8188/health) returns `ok`, create your first account. Replace the example email and name, then enter a password of at least 12 characters at the prompt.

```sh
docker compose exec app dotnet Plate.Web.dll create-user --email alex@example.test --name Alex
```

Open **[localhost:8188](http://localhost:8188)** and sign in. For access from your phone, [set up HTTPS](docs/self-hosting.md#https).

## Plate in action

<p align="center">
  <img src="docs/images/log-set.gif" width="40%" alt="Logging a second set of barbell rows starts the rest timer and highlights the next set">
  &nbsp;&nbsp;
  <img src="docs/images/log-food.gif" width="40%" alt="Typing salmon, cooked rice and broccoli, reviewing the matches and reducing the salmon portion by 10 grams">
</p>

**In the gym**, tap the circle to log a set. The rest timer starts and shows what's next. If you lose signal during a workout, Plate queues sets on that device and sends them when you reconnect.

**At dinner**, type `200 g salmon, 150 g cooked rice, 100 g broccoli`. Check the matches, adjust the amounts, and save the meal. The recording shows Plate's built-in parser. [Optional OpenRouter features](docs/administration.md#ai-models-label-photos-and-voice-input) add dictation, meal photos, and nutrition label reading.

### See what changes over time

Plate starts with a maintenance estimate from your profile. Once you have enough weigh-ins and food logs, it updates that estimate weekly using your intake and weight trend. The [calculation rules](SPEC.md#55-adaptive-maintenance-estimate) explain which days count.

![Progress in light mode on desktop, with charts of trend weight, estimated bench press maximum, calories and protein](docs/images/progress.png)

## Self-hosting

The [standalone stack](self-host/compose.yaml) runs Plate and PostgreSQL 18 on a private Docker network. Only Plate is reachable on localhost. Setup generates a database password and stores your settings in `.env` and persistent data in `state/`. See the [hosting guide](docs/self-hosting.md) for HTTPS, backups, updates and optional integrations.

<details>
<summary><strong>Invite someone or manage an account</strong></summary>

There is no public registration. Use the quickstart's `create-user` command or create a single-use invite on the host. Copy the link when it appears. Plate shows it only once.

```sh
docker compose exec app dotnet Plate.Web.dll invite create --expires 7d
```

To reset a password, substitute the account email and enter the new password at the prompt.

```sh
docker compose exec app dotnet Plate.Web.dll reset-password --email alex@example.test
```

To **permanently delete an account**, use the following command and re-enter the email to confirm.

```sh
docker compose exec app dotnet Plate.Web.dll delete-user --email alex@example.test
```

See [Users and invites](docs/administration.md#users-and-invites) for account recovery and passkeys.

</details>

## Documentation

| Guide | Topics |
| --- | --- |
| [Using Plate](docs/usage.md) | Training, food, targets, reminders, [iPhone checks](docs/iphone-checklist.md) and data export |
| [Self-hosting](docs/self-hosting.md) | Setup, HTTPS, account creation, backups and upgrades |
| [Original deployment](docs/hosting.md) | [Configuration](docs/hosting.md#configuration), Cloudflare, backups, [deploying from anywhere](docs/hosting.md#deploying-from-anywhere) and [updating base images](docs/hosting.md#updating-base-images) |
| [Administration](docs/administration.md) | [Admin](docs/administration.md#admin), optional integrations, [CLI commands](docs/administration.md#cli-reference) and [feedback triage](docs/feedback-triage.md) |
| [Development](docs/development.md) | Architecture, local setup, tests, translations and [screenshot tools](design-samples/README.md) |
| [Engineering notes](SPEC.md) | Calculation rules, data model, [project conventions](AGENTS.md), [performance plan](docs/plans/2026-11-05-performance-plan.md) and [probes](tools/perf/README.md) |

## Food data and licences

Plate is [MIT licensed](LICENSE). The bundled food database includes public-domain USDA FoodData Central records and data © [Open Food Facts](https://world.openfoodfacts.org) contributors under the [ODbL 1.0](https://opendatacommons.org/licenses/odbl/1-0/). The optional private dishes file is excluded from the repository.

See [food data sources](docs/development.md#food-data), the [matcher benchmark](tools/matchbench/README.md), and [licences and attribution](docs/credits.md) for details.
