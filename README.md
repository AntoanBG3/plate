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
  <a href="#quickstart"><strong>Quickstart</strong></a> ·
  <a href="#plate-in-action">Demos</a> ·
  <a href="#self-hosting">Hosting</a> ·
  <a href="#documentation">Docs</a>
</p>

![Plate in dark mode on three phones showing a workout, today's remaining calories and protein, and a meal log](docs/images/plate.png)

Plate puts your next workout, remaining calories, and weight trend on one screen. Install it on your phone or use it in a browser. The interface is available in English and Bulgarian, with light and dark themes.

- **Training** · Pick a two-, three-, or four-day plan, build a template, or start an empty workout. Plate uses your last session to suggest the next weight and reps.
- **Nutrition** · Type a meal, scan a barcode, or reuse a recipe. Change a portion and see the calories and macros update before you save.
- **Progress** · Compare strength, weekly sets per muscle, bodyweight, and food intake. Past days keep the targets you had at the time.
- **Your server** · Create separate accounts by invitation, sign in with a password or passkey, and export your data as CSV files.

## Quickstart

You'll need Git, Docker with a current version of Compose, and support for Linux AMD64 containers. Docker builds the app and runs PostgreSQL alongside it. No API key is required.

```sh
git clone https://github.com/AntoanBG3/plate.git
cd plate
mkdir -p keys data
cp docker/.env.example docker/.env
```

Set `POSTGRES_PASSWORD` in your new `docker/.env` file to a random password. On Linux, make sure the app container (UID 1000) can write to `keys/`. Then build and start Plate.

```sh
docker compose -f docker/docker-compose.yml \
  -f docker/docker-compose.build.yml \
  -f docker/docker-compose.local.yml up -d --build
```

Once [localhost:8088/health](http://localhost:8088/health) returns `ok`, create your first account. Replace the example email and name, then enter a password of at least 12 characters at the prompt.

```sh
docker exec -it plate-app dotnet Plate.Web.dll create-user --email alex@example.test --name Alex
```

Open **[localhost:8088](http://localhost:8088)** and sign in. This setup uses development settings and only accepts connections from this computer. For access from your phone, follow [Self-hosting](#self-hosting).

## Plate in action

<p align="center">
  <img src="docs/images/log-set.gif" width="40%" alt="Logging a second set of barbell rows starts the rest timer and highlights the next set">
  &nbsp;&nbsp;
  <img src="docs/images/log-food.gif" width="40%" alt="Typing salmon, cooked rice and broccoli, reviewing the matches and reducing the salmon portion by 10 grams">
</p>

**In the gym**, tap the circle to log a set. The rest timer starts and shows what's next. If you lose signal during a workout, Plate queues sets on that device and sends them when you reconnect.

**At dinner**, type `200 g salmon, 150 g cooked rice, 100 g broccoli`. Check the matches, adjust the amounts, and save the meal. The demo uses Plate's built-in parser. [Optional OpenRouter features](docs/administration.md#ai-models-label-photos-and-voice-input) add dictation, meal photos, and nutrition label reading.

### See what changes over time

Plate starts with a maintenance estimate from your profile. Once you have enough weigh-ins and food logs, it updates that estimate weekly using your intake and weight trend. The [calculation rules](SPEC.md#55-adaptive-maintenance-estimate) explain which days count.

![Progress in light mode on desktop, with charts of trend weight, estimated bench press maximum, calories and protein](docs/images/progress.png)

## Self-hosting

Plate runs on ASP.NET Core and PostgreSQL 18. The production [Compose file](docker/docker-compose.yml) uses Cloudflare Tunnel and stores persistent state in the checkout. Review the [example environment file](docker/.env.example) and [hosting guide](docs/hosting.md) before deploying.

<details>
<summary><strong>Set up HTTPS and install Plate on iPhone</strong></summary>

Use the same `docker/.env`, `keys/`, and `data/` preparation as in the quickstart. Set the allowed hosts, passkey domain, and trusted proxy for your deployment. Connect the proxy to the external `tunnel` network. The reference Cloudflare public hostname maps `plate.peychev.uk` to `http://plate-app:8080`. Use your own domain and apply Cloudflare Access only to `/admin`.

With access to the prebuilt image, start the stack with `docker compose -f docker/docker-compose.yml up -d`. To build locally, use the quickstart command without `-f docker/docker-compose.local.yml`.

On iPhone, open your HTTPS site in Safari, sign in, and choose **Share → Add to Home Screen → Add**. Plate also shows [installation instructions](docs/usage.md#installing-on-iphone) under **Settings**.

</details>

<details>
<summary><strong>Invite someone or manage an account</strong></summary>

There is no public registration. Use the quickstart's `create-user` command or create a single-use invite on the host. Copy the link when it appears. Plate shows it only once.

```sh
docker exec plate-app dotnet Plate.Web.dll invite create --expires 7d
```

To reset a password, substitute the account email and enter the new password at the prompt.

```sh
docker exec -it plate-app dotnet Plate.Web.dll reset-password --email alex@example.test
```

To **permanently delete an account**, use the following command and re-enter the email to confirm.

```sh
docker exec -it plate-app dotnet Plate.Web.dll delete-user --email alex@example.test
```

See [Users and invites](docs/administration.md#users-and-invites) for account recovery and passkeys.

</details>

<details>
<summary><strong>Back up and restore</strong></summary>

Make two changes to the host backup job.

1. Create a custom-format dump with `pg_dump -Fc` and verify it with `pg_restore --list`.
2. Exclude the live `plate/db/` directory from the file copy. Keep `keys/`, `data/`, and `docker/.env` in the protected backup.

To restore, stop the app, load the verified dump into a fresh database with `pg_restore --no-owner`, and restart the app. The [backup and recovery guide](docs/hosting.md#backups) includes the commands and an isolated restore drill.

</details>

## Documentation

| Guide | Topics |
| --- | --- |
| [Using Plate](docs/usage.md) | Training, food, targets, reminders, [iPhone checks](docs/iphone-checklist.md) and data export |
| [Hosting](docs/hosting.md) | [Configuration](docs/hosting.md#configuration), Cloudflare, backups, [deploying from anywhere](docs/hosting.md#deploying-from-anywhere) and [updating base images](docs/hosting.md#updating-base-images) |
| [Administration](docs/administration.md) | [Admin](docs/administration.md#admin), optional integrations, [CLI commands](docs/administration.md#cli-reference) and [feedback triage](docs/feedback-triage.md) |
| [Development](docs/development.md) | Architecture, local setup, tests, translations and [screenshot tools](design-samples/README.md) |
| [Engineering notes](SPEC.md) | Calculation rules, data model, [project conventions](AGENTS.md), [performance plan](docs/plans/2026-11-05-performance-plan.md) and [probes](tools/perf/README.md) |

## Food data and licences

Plate is [MIT licensed](LICENSE). The bundled food database includes public-domain USDA FoodData Central records and data © [Open Food Facts](https://world.openfoodfacts.org) contributors under the [ODbL 1.0](https://opendatacommons.org/licenses/odbl/1-0/). The optional private dishes file is excluded from the repository.

See [food data sources](docs/development.md#food-data), the [matcher benchmark](tools/matchbench/README.md), and [licences and attribution](docs/credits.md) for details.
