# The diploma version of Plate

Plate is Antoan's diploma project: the state exam for a third-degree professional qualification as "Приложен програмист" (code 481030), specialty "Приложно програмиране" (code 4810301). The topic is "Система за проследяване на тренировки и хранене с интелигентен анализ".

`main` is the app people use every day at plate.peychev.uk. The `diploma` branch is the version for the examiners: the same app, plus what the assignment asks for and `main` doesn't have. Everything about the diploma is in this folder:

- [01-zadanie.md](01-zadanie.md): the signed assignment, word for word. It decides what has to exist. If anything else here disagrees with it, the assignment wins.
- [demo-script.md](demo-script.md): how to start the demo and what to show.
- [refs/](refs/): the ministry's exam programme (НИП, with the grading criteria on pages 38 and 39) and the state standard for the profession (ДОС).
- [02-struktura-na-zapiskata.md](02-struktura-na-zapiskata.md) and [diagrams/](diagrams/): outline and diagrams for the written note. Both are older than the assignment, see [The written note](#the-written-note).

`AGENTS.md` and `SPEC.md` in the root describe how the app works and how to work on it. They apply here too, except where this file says otherwise.

## Dates

| Date | What is checked |
|---|---|
| 11 January 2027 | The plan, the structure of the note and the choice of technologies |
| 15 February 2027 | The database and the theory (Chapter 1) |
| 15 March 2027 | The working prototype and the analysis (Chapter 2) |
| 12 April 2027 | Everything: the work, its layout and the demonstration |
| 29 April 2027 | Handing in |

The practical defence is ten minutes in all: a demonstration, and a small task to change the code in front of the examiners. So prefer code that is easy to find and explain over clever code, and keep a change quick to show (see [Changing code live](#changing-code-live)).

## Rules of this branch

- `main` is merged into `diploma`, never the other way round: every push to `main` goes live. `tests/js/diploma-branch.test.cjs` makes the checks fail if this version reaches `main` or a pull request would take it there.
- Something the live app needs as well, such as a bug fix, is made on a branch from `main`, goes live as usual, and comes here with the next merge.
- Branch from `diploma` and open the pull request against it: `gh pr create --base diploma`. Pushes to `diploma` and pull requests run all checks on GitHub. Nothing from here is published or deployed, and nothing gets a What's new entry.
- Put new features in files of their own (a controller, a folder under `Features/`, a class in `Plate.Core`) where that is natural. Files that often change on `main` are where merges hurt.
- The local database is `plate_diploma`, so this branch's migrations don't touch the one `main` uses.
- The repository is public. Names of teachers, the school, the class and real people's data stay out of it.

## What the assignment asks for, and where it stands

The first yes-or-no criterion for being admitted to the defence is that the work matches the points of the assignment (НИП), so one missing point can stop everything. "Интелигентен анализ" here means formulas, statistics and rules. It has to work without a language model and without internet; the app's AI features are an extra.

Checked against the code on 22 December 2026. Paths are under `src/`. Update the table when something is finished; it is also the map for the defence.

| Requirement | Now | Still to do, and where to start |
|---|---|---|
| Relational database and model layer | Done: PostgreSQL 18, EF Core, `Plate.Web/Data` | |
| CRUD: workouts, meals | Done: `TrainController`, `FoodController` | |
| CRUD: users | Partly: invites and password resets under `/admin`; roles and deletion only from the command line (`Plate.Web/Cli`) | A users page for the administrator: list, change role, delete |
| CRUD: exercises | Partly: add, rename and archive (`Features/Training/ExerciseService.cs`) | Edit the other fields, delete one that was never used |
| CRUD: foods | Partly: add (`Features/Food/ManualFoodService.cs`) | Edit and delete one's own foods. Past entries keep the values they were logged with |
| CRUD: measurements | Partly: today's weight (`TodayController`) | Any date, edit, delete, a history list |
| Roles: administrator, trainer, user | Partly: one role, `Dev` (`Features/Admin/AdminPolicy.cs`) | A trainer role that the administrator gives |
| The trainer creates programs and assigns them to users | Missing | A program is a named group of workout templates; assigning it copies them to the user. `TemplateService.CreateFromStarterPlanAsync` and `DuplicateAsync` already do the copying |
| Authentication and authorization | Done: Identity, passkeys, a query filter per user | Policies for the new role |
| Calories and macros eaten | Done | |
| Calories burned | Missing | MET × kg × hours, from the start and end of a session (`Plate.Core/Domain/Training.cs`) |
| Profile with a goal | Partly: direction and pace (`SettingsController.Goal`) | A target weight |
| BMI, basal metabolism, daily energy need | Partly: the need (`Plate.Core/Nutrition/Maintenance.cs`, `AdaptiveMaintenance.cs`). BMI is only an internal cap in `MacroTargets.cs` | Show BMI with its category; add basal metabolism |
| Moving average and statistics for a chosen period | Partly: an exponential average (`Plate.Core/Nutrition/TrendWeight.cs`) | Simple moving average, mean, median, lowest and highest for the period |
| Forecast for reaching the goal (linear regression) | Missing | Regression over the weigh-ins, giving the date the target weight is reached |
| Recommendations by rules | Partly: while cutting (`Plate.Core/Nutrition/CutCheck.cs`) | A short list of rules for every goal, each with its reason |
| Sample daily menu for the calorie target | Missing | Choose foods and amounts per meal with a greedy or dynamic programming algorithm. `Plate.Core/Training/PlateMath.cs` is an example of the second |
| Dashboard with charts | Partly: weight, calories, protein, sets per muscle | Calorie balance, carbohydrates and fat, training volume over the period |
| Search and filter foods and exercises | Partly: search | Filter exercises by muscle and equipment (`Views/Shared/ExercisePicker.cshtml`), foods by a category they don't have yet |
| Reports by period | Missing: `Features/Body/BodyAnalytics.cs` always takes 28 days | From and to dates, for the statistics and the charts |
| Responsive design | Partly: one column of at most 640 px (`wwwroot/css/app.css`) | A layout that uses a tablet and a desktop screen |
| Readable, documented code | Partly: tests and `SPEC.md`; under half of the public methods have a summary | Summaries on the calculations and on everything new |
| Safe working conditions (ЗБУТ) | Missing | A section in the note |

Every calculation goes into `Plate.Core` as a pure function, with tests against values worked out by hand first. The assignment asks for exactly that ("тестване с предварително изчислени очаквани стойности").

### Order of work

1. The trainer role, programs and the other new tables and columns, so that the database is settled by 15 February.
2. The gaps in CRUD: foods, exercises, measurements, users.
3. The analysis: BMI and basal metabolism, statistics, forecast, recommendations, calories burned, the menu.
4. Charts, filters and reports by period, by 15 March.
5. The layout for wide screens, then only fixes, by 12 April.

### To confirm with Antoan before building

These are proposals, not decisions:

- Calories burned are shown but don't change the day's target, because the target already counts activity.
- A trainer assigns programs and sees who has them, but doesn't read anyone's diary.
- Basal metabolism is shown beside the daily need and doesn't replace how it is calculated.

Three places in `SPEC.md` rule out what the assignment asks for: no sharing between accounts (section 1), no basal metabolism (section 5.5) and no page that grants a role (section 9). Change each one together with the feature.

## Running it

```sh
bash tools/demo/run.sh           # add --reset to start over with an empty database
```

It needs Docker and the .NET 10 SDK. It starts the database, creates the accounts, fills in four weeks of data that end today, and runs the app on http://localhost:5130. The first start takes about a minute, later ones about 20 seconds. No internet or API key is needed once the packages and the database image are on the computer; without a key, typed food is read by the built-in parser.

| Account | For |
|---|---|
| `demo@plate.local` | Four weeks of workouts, weight and food |
| `student2@plate.local` | An empty account, to show that accounts can't see each other |
| `admin@plate.local` | The administrator |

The password for all three is `DemoPlate2026!`. They exist only in this local database. `/admin` also asks for a passkey, which you add in Settings the first time.

`tools/demo/seed.sql` is plain SQL. When a migration changes a table it fills, `DemoSeedTests` fails and the script needs the same change. Extend it with every new feature, so there is always something to show.

## Changing code live

Keep `tools/demo/run.sh` running and reload the page after a change; it doesn't refresh by itself. Measured on a 4-core server:

| Change | Where | Shows after |
|---|---|---|
| A Bulgarian text | `src/Plate.Web/Resources/strings.bg.json`; the key is the English text in the view | at once |
| Colour, size, spacing | `src/Plate.Web/wwwroot/css/app.css` | at once |
| A calculation | `src/Plate.Core/`, its test is in `tests/Plate.Core.Tests` | under a second |
| A screen | `src/Plate.Web/Views/` | 1 to 2 seconds |
| A constant (`public const`) | mostly `src/Plate.Core/` | about 20 seconds, the app restarts by itself |
| A new column | the class in `src/Plate.Core/Domain`, then `dotnet ef migrations add <Name> --project src/Plate.Web --output-dir Data/Migrations` | after a restart |

One test class runs with `dotnet test tests/Plate.Core.Tests --filter "FullyQualifiedName~PlateMathTests"`.

## Taking in main

Do it often, at least before every check date, and always as a merge:

```sh
git fetch origin && git merge origin/main
bash tools/demo/run.sh --reset   # the app starts and the data loads
bash tools/check.sh              # on Linux without a browser, leave the browser tests to GitHub
```

Migrations are the one risk. If `AppDbContextModelSnapshot.cs` conflicts, take the one from `main` and make this branch's migrations again as a single one. That is safe because no real database has them:

```sh
cd src/Plate.Web/Data/Migrations
git rm -f $(git diff --name-only --relative --no-renames --diff-filter=A origin/main HEAD -- .)   # this branch's own migrations
git checkout --theirs AppDbContextModelSnapshot.cs && git add AppDbContextModelSnapshot.cs
cd - && dotnet ef migrations add Diploma --project src/Plate.Web --output-dir Data/Migrations
```

SQL written by hand in a deleted migration has to be copied into the new one. `TargetHistoryModelTests` fails when the snapshot doesn't match the classes.

## The written note

Work on it starts when Antoan says so. The outline and the diagrams are from 30 November, before the assignment was signed: the outline has four chapters and the assignment wants three with other contents, and the diagrams show the database as it was then. Redo the outline from [01-zadanie.md](01-zadanie.md), and the diagrams once the tables are settled.
