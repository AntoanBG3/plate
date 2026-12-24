-- Four weeks of demo data for demo@plate.local: workouts, weigh-ins, meals, a recipe and saved meals, and two programs from
-- trainer@plate.local, one followed since the start and one waiting for an answer. Around them, ten more accounts (one a
-- second trainer) with programs, workouts and weigh-ins, so that the lists have something to show.
-- tools/demo/run.sh loads it into the local database on every start. DemoSeedTests loads it into the current schema, so
-- a renamed or removed column fails there first. It can run again on any day: it replaces only the demo accounts' data,
-- dated up to today. Create the four accounts of run.sh with create-user before running it; the ten are made here.

BEGIN;

-- The ten more people, with the password of the demo account.
CREATE TEMP TABLE demo_people ON COMMIT DROP AS
SELECT * FROM (VALUES
    ('ivan',      'Иван',      'Male',   182, 1990, 86.0,  0.00),
    ('desislava', 'Десислава', 'Female', 166, 1998, 63.5, -0.05),
    ('kristina',  'Кристина',  'Female', 171, 2001, 70.2, -0.30),
    ('martin',    'Мартин',    'Male',   178, 2003, 71.0,  0.20),
    ('nikolay',   'Николай',   'Male',   185, 1985, 96.4, -0.45),
    ('petar',     'Петър',     'Male',   176, 1995, 79.8,  0.05),
    ('raya',      'Рая',       'Female', 163, 2004, 57.1,  0.10),
    ('stefan',    'Стефан',    'Male',   190, 1979, 101.5, -0.60),
    ('viktoria',  'Виктория',  'Female', 169, 1993, 66.0, -0.20),
    ('yoana',     'Йоана',     'Female', 174, 1999, 68.3,  0.00)
) AS p (login, name, sex, height, born, weight, weekly); -- the weight four weeks ago and its change per week, in kg

INSERT INTO "AspNetUsers" ("Id", "UserName", "NormalizedUserName", "Email", "NormalizedEmail", "PasswordHash", "SecurityStamp",
    "ConcurrencyStamp", "EmailConfirmed", "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount")
SELECT gen_random_uuid()::text, email, upper(email), email, upper(email), demo."PasswordHash", gen_random_uuid()::text,
    gen_random_uuid()::text, demo."EmailConfirmed", false, false, true, 0
FROM (SELECT login || '@plate.local' AS email FROM demo_people) p
JOIN "AspNetUsers" demo ON demo."Email" = 'demo@plate.local'
ON CONFLICT ("NormalizedUserName") DO NOTHING;

INSERT INTO "Profiles" ("UserId", "DisplayName", "TimeZoneId", "Goal", "TargetRatePercentPerWeek", "DefaultWeightIncrementKg")
SELECT u."Id", p.name, 'Europe/Sofia', 'Maintain', 0, 2.5
FROM demo_people p JOIN "AspNetUsers" u ON u."Email" = p.login || '@plate.local'
ON CONFLICT ("UserId") DO NOTHING;

DO $$
DECLARE
    v_email      text := 'demo@plate.local';
    v_uid        text;
    v_trainer    text;
    v_accounts   text[] := ARRAY(SELECT "Id" FROM "AspNetUsers" WHERE "Email" LIKE '%@plate.local'); -- all the demo ones
    v_today      date := (now() AT TIME ZONE 'Europe/Sofia')::date;

    -- Templates
    v_tpl_ua     int;
    v_tpl_la     int;
    v_tpl_ub     int;
    v_tpl_lb     int;

    -- The trainer's programs
    v_program    int;
    v_assignment int;
    v_workout    int;

    -- Exercise IDs (from ExerciseCatalogue.cs)
    v_ex_bench   int;
    v_ex_row     int;
    v_ex_incdb   int;
    v_ex_lat     int;
    v_ex_latr    int;
    v_ex_tri     int;

    v_ex_squat   int;
    v_ex_rdl     int;
    v_ex_legp    int;
    v_ex_lcurl   int;
    v_ex_scalf   int;
    v_ex_crunch  int;

    v_ex_ohp     int;
    v_ex_pullup  int;
    v_ex_dbbench int;
    v_ex_crow    int;
    v_ex_face    int;
    v_ex_curl    int;

    v_ex_dead    int;
    v_ex_bss     int;
    v_ex_legext  int;
    v_ex_scurl   int;
    v_ex_seatc   int;
    v_ex_hleg    int;
    v_own_ex     int;

    -- Loop helpers
    v_w          int;
    v_sess_id    int;
    v_se_id      int;
    v_start      timestamptz;
    v_d          int;
    v_day        date;
    v_wt         numeric(6,2);
    v_weights    numeric(6,2)[] := ARRAY[
        82.40, 82.55, 82.20, 82.10, 82.30, 81.95, 81.90,
        82.05, 81.80, 81.75, 81.90, 81.60, 81.50, 81.65,
        81.45, 81.35, 81.50, 81.25, 81.15, 81.30, 81.10,
        81.05, 80.95, 81.10, 80.85, 80.80, 80.90, 80.75,
        80.70
    ];
    v_waists     numeric(5,1)[] := ARRAY[88.0, 87.6, 87.1, 86.8]; -- once a week, not today: adding it can be shown

    -- Saved meals & Recipe
    v_sm1        int;
    v_sm2        int;
    v_recipe_fi  int;

    -- Food variation helpers
    v_kcal_var   numeric(7,1);
    v_prot_var   numeric(6,1);
    v_carb_var   numeric(6,1);
    v_fat_var    numeric(6,1);
BEGIN
    SELECT "Id" INTO v_uid
    FROM "AspNetUsers"
    WHERE lower("Email") = lower(v_email)
    LIMIT 1;

    IF v_uid IS NULL THEN
        RAISE EXCEPTION 'User % not found in AspNetUsers. Create it first with create-user.', v_email;
    END IF;

    SELECT "Id" INTO v_trainer FROM "AspNetUsers" WHERE "Email" = 'trainer@plate.local';
    IF v_trainer IS NULL THEN
        RAISE EXCEPTION 'User trainer@plate.local not found in AspNetUsers. Create it first with create-user.';
    END IF;

    -- 1. Clean existing demo data for these users only (idempotent re-seed). What was made, assigned or accepted while
    -- showing the app goes too, and so does a trainer role given to someone else.
    DELETE FROM "Programs"            WHERE "UserId" = ANY (v_accounts);
    DELETE FROM "TrainerRequests"     WHERE "UserId" = ANY (v_accounts);
    DELETE FROM "Sessions"            WHERE "UserId" = ANY (v_accounts);
    DELETE FROM "Templates"           WHERE "UserId" = ANY (v_accounts);
    DELETE FROM "Exercises"           WHERE "OwnerUserId" = ANY (v_accounts);
    DELETE FROM "AspNetUserRoles"     WHERE "UserId" = ANY (v_accounts) AND "UserId" <> v_trainer
                                        AND "RoleId" IN (SELECT "Id" FROM "AspNetRoles" WHERE "Name" = 'Trainer');
    DELETE FROM "ExerciseSettings"    WHERE "UserId" = ANY (v_accounts);
    DELETE FROM "Bodyweights"         WHERE "UserId" = ANY (v_accounts);
    DELETE FROM "FoodLog"             WHERE "UserId" = ANY (v_accounts);
    DELETE FROM "SavedMeals"          WHERE "UserId" = ANY (v_accounts);
    DELETE FROM "MaintenanceEstimates" WHERE "UserId" = ANY (v_accounts);
    DELETE FROM "NutritionTargetDays" WHERE "UserId" = ANY (v_accounts);
    DELETE FROM "FoodItems"           WHERE "OwnerUserId" = ANY (v_accounts);

    -- The other accounts are shown empty: without the figures the app would calculate a target from.
    UPDATE "Profiles"
    SET "HeightCm" = NULL, "Sex" = NULL, "BirthYear" = NULL, "ActivityLevel" = NULL, "InitialMaintenanceKcal" = NULL,
        "Goal" = 'Maintain', "TargetRatePercentPerWeek" = 0, "GoalWeightKg" = NULL, "GoalChangedOn" = NULL, "CutStartedOn" = NULL,
        "ProteinGramsPerKg" = NULL
    WHERE "UserId" = ANY (v_accounts) AND "UserId" <> v_uid;

    -- 2. Configure realistic Bulgarian profile (Cut -0.5%/week, 4 weeks in)
    UPDATE "Profiles"
    SET "DisplayName"              = 'Александър',
        "TimeZoneId"               = 'Europe/Sofia',
        "HeightCm"                 = 180,
        "Sex"                      = 'Male',
        "BirthYear"                = 2006,
        "ActivityLevel"            = 'Active',
        "InitialMaintenanceKcal"   = 2760, -- typed in by the user; without it the app would start from the formula
        "Goal"                     = 'Cut',
        "TargetRatePercentPerWeek" = 0.50,
        "GoalWeightKg"             = 78.00,
        "ProteinGramsPerKg"        = NULL,
        "WeeklySummaryEnabled"     = false,
        "CutStartedOn"             = v_today - 28,
        "GoalChangedOn"            = v_today - 28,
        "DietBreakUntil"           = NULL,
        "LastDietBreakStartedOn"   = NULL,
        "LastDietBreakEndedOn"     = NULL,
        "CutCheckDismissedUntil"   = NULL,
        "DefaultWeightIncrementKg" = 2.50,
        "BarWeightKg"              = 20.00,
        "Theme"                    = 'Light',
        "Language"                 = 'Bulgarian',
        "OnboardedAt"              = NOW() - INTERVAL '28 days',
        "ChangelogSeenAt"          = NOW()
    WHERE "UserId" = v_uid;

    -- 3. Resolve shared exercise IDs (seeded by ExerciseCatalogue.cs)
    SELECT "Id" INTO v_ex_bench   FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Bench press';
    SELECT "Id" INTO v_ex_row     FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Barbell row';
    SELECT "Id" INTO v_ex_incdb   FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Incline dumbbell press';
    SELECT "Id" INTO v_ex_lat     FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Lat pulldown';
    SELECT "Id" INTO v_ex_latr    FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Lateral raise';
    SELECT "Id" INTO v_ex_tri     FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Triceps pushdown';

    SELECT "Id" INTO v_ex_squat   FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Squat';
    SELECT "Id" INTO v_ex_rdl     FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Romanian deadlift';
    SELECT "Id" INTO v_ex_legp    FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Leg press';
    SELECT "Id" INTO v_ex_lcurl   FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Lying leg curl';
    SELECT "Id" INTO v_ex_scalf   FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Standing calf raise';
    SELECT "Id" INTO v_ex_crunch  FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Cable crunch';

    SELECT "Id" INTO v_ex_ohp     FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Overhead press';
    SELECT "Id" INTO v_ex_pullup  FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Pull-up';
    SELECT "Id" INTO v_ex_dbbench FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Dumbbell bench press';
    SELECT "Id" INTO v_ex_crow    FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Seated cable row';
    SELECT "Id" INTO v_ex_face    FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Face pull';
    SELECT "Id" INTO v_ex_curl    FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Dumbbell curl';

    SELECT "Id" INTO v_ex_dead    FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Deadlift';
    SELECT "Id" INTO v_ex_bss     FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Bulgarian split squat';
    SELECT "Id" INTO v_ex_legext  FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Leg extension';
    SELECT "Id" INTO v_ex_scurl   FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Seated leg curl';
    SELECT "Id" INTO v_ex_seatc   FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Seated calf raise';
    SELECT "Id" INTO v_ex_hleg    FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Hanging leg raise';

    IF v_ex_bench IS NULL OR v_ex_squat IS NULL OR v_ex_dead IS NULL THEN
        RAISE EXCEPTION 'Shared exercises are not seeded yet. Start the app once first.';
    END IF;

    -- An exercise of the user's own (Settings > Custom exercises)
    INSERT INTO "Exercises" ("Name", "PrimaryMuscle", "Equipment", "OwnerUserId", "IsArchived")
    VALUES ('Ходене с дъмбели', 'Forearms', 'Dumbbell', v_uid, false) RETURNING "Id" INTO v_own_ex;
    INSERT INTO "ExerciseMuscles" ("ExerciseId", "Muscle") VALUES (v_own_ex, 'Abs'), (v_own_ex, 'Back');

    -- 4. Per-exercise notes, a bar weight for the plate calculator (leg press) and weight steps other than the default 2.5 kg
    INSERT INTO "ExerciseSettings" ("UserId", "ExerciseId", "Note", "BarWeightKg", "WeightIncrementKg") VALUES
        (v_uid, v_ex_bench,   'Среден хват, кратка пауза на гърдите',  NULL,  NULL),
        (v_uid, v_ex_squat,   'Стойка на дупка 5, равни обувки',       NULL,  NULL),
        (v_uid, v_ex_legp,    'Платформата тежи 30 кг, стъпала ниско', 30.00, 5.00),
        (v_uid, v_ex_incdb,   NULL,                                    NULL,  2.00),
        (v_uid, v_ex_dbbench, NULL,                                    NULL,  2.00),
        (v_uid, v_ex_bss,     NULL,                                    NULL,  2.00),
        (v_uid, v_ex_latr,    NULL,                                    NULL,  1.00),
        (v_uid, v_ex_curl,    NULL,                                    NULL,  1.00);

    -- 5. Workout templates (4-day Upper/Lower)
    INSERT INTO "Templates" ("UserId", "Name", "SortOrder", "IsArchived")
    VALUES (v_uid, 'Горна част A', 0, false) RETURNING "Id" INTO v_tpl_ua;
    INSERT INTO "Templates" ("UserId", "Name", "SortOrder", "IsArchived")
    VALUES (v_uid, 'Долна част A', 1, false) RETURNING "Id" INTO v_tpl_la;
    INSERT INTO "Templates" ("UserId", "Name", "SortOrder", "IsArchived")
    VALUES (v_uid, 'Горна част B', 2, false) RETURNING "Id" INTO v_tpl_ub;
    INSERT INTO "Templates" ("UserId", "Name", "SortOrder", "IsArchived")
    VALUES (v_uid, 'Долна част B', 3, false) RETURNING "Id" INTO v_tpl_lb;

    INSERT INTO "TemplateExercises" ("TemplateId", "ExerciseId", "SortOrder", "WorkingSets", "RepMin", "RepMax", "RestSeconds") VALUES
        (v_tpl_ua, v_ex_bench,   0, 3,  6,  8, 150),
        (v_tpl_ua, v_ex_row,     1, 3,  8, 10, 120),
        (v_tpl_ua, v_ex_incdb,   2, 3,  8, 12, 120),
        (v_tpl_ua, v_ex_lat,     3, 3,  8, 12,  90),
        (v_tpl_ua, v_ex_latr,    4, 3, 12, 15,  60),
        (v_tpl_ua, v_ex_tri,     5, 3, 10, 12,  60),

        (v_tpl_la, v_ex_squat,   0, 3,  5,  8, 180),
        (v_tpl_la, v_ex_rdl,     1, 3,  8, 10, 150),
        (v_tpl_la, v_ex_legp,    2, 3, 10, 12, 120),
        (v_tpl_la, v_ex_lcurl,   3, 3, 10, 12,  90),
        (v_tpl_la, v_ex_scalf,   4, 3, 12, 15,  60),
        (v_tpl_la, v_ex_crunch,  5, 3, 12, 15,  60),

        (v_tpl_ub, v_ex_ohp,     0, 3,  6,  8, 150),
        (v_tpl_ub, v_ex_pullup,  1, 3,  6, 10, 120),
        (v_tpl_ub, v_ex_dbbench, 2, 3,  8, 12, 120),
        (v_tpl_ub, v_ex_crow,    3, 3, 10, 12,  90),
        (v_tpl_ub, v_ex_face,    4, 3, 12, 15,  60),
        (v_tpl_ub, v_ex_curl,    5, 3, 10, 12,  60),

        (v_tpl_lb, v_ex_dead,    0, 3,  5,  6, 180),
        (v_tpl_lb, v_ex_bss,     1, 3,  8, 10, 120),
        (v_tpl_lb, v_ex_legext,  2, 3, 10, 12,  90),
        (v_tpl_lb, v_ex_scurl,   3, 3, 10, 12,  90),
        (v_tpl_lb, v_ex_seatc,   4, 3, 12, 15,  60),
        (v_tpl_lb, v_ex_hleg,    5, 3, 10, 15,  60);

    -- 5a. These templates came from a trainer's program, accepted before the first workout. The program holds the same
    -- workouts, and the link (AssignmentId) is what lets the trainer see how many of them are done.
    INSERT INTO "Programs" ("UserId", "Name", "Description")
    VALUES (v_trainer, 'Горна и долна част, 4 дни', 'Четири тренировки седмично: две за горна и две за долна част. Почивай поне един ден между двете тренировки за една и съща част.')
    RETURNING "Id" INTO v_program;
    INSERT INTO "Templates" ("UserId", "ProgramId", "Name", "SortOrder", "IsArchived")
    SELECT v_trainer, v_program, "Name", "SortOrder", false FROM "Templates" WHERE "UserId" = v_uid;
    INSERT INTO "TemplateExercises" ("TemplateId", "ExerciseId", "SortOrder", "WorkingSets", "RepMin", "RepMax", "RestSeconds")
    SELECT workout."Id", e."ExerciseId", e."SortOrder", e."WorkingSets", e."RepMin", e."RepMax", e."RestSeconds"
    FROM "TemplateExercises" e
    JOIN "Templates" copy ON copy."Id" = e."TemplateId" AND copy."UserId" = v_uid
    JOIN "Templates" workout ON workout."ProgramId" = v_program AND workout."Name" = copy."Name";
    INSERT INTO "ProgramAssignments" ("ProgramId", "UserId", "Status", "AssignedAt", "RespondedAt")
    VALUES (v_program, v_uid, 'Accepted', NOW() - INTERVAL '29 days', NOW() - INTERVAL '28 days')
    RETURNING "Id" INTO v_assignment;
    UPDATE "Templates" SET "AssignmentId" = v_assignment WHERE "UserId" = v_uid;
    -- Two comments the person has read and a new one for them only, which Today shows.
    INSERT INTO "ProgramComments" ("ProgramId", "AssignmentId", "Text", "CreatedAt") VALUES
        (v_program, NULL, 'Първата седмица е за техниката. Избери тежест, с която остават поне две повторения в запас.', NOW() - INTERVAL '28 days'),
        (v_program, NULL, 'Почивай пълните две минути и половина на лежанката и клека.', NOW() - INTERVAL '14 days'),
        (v_program, v_assignment, 'Готов си за 75 кг на лежанката. Ако последната серия не излезе, повтори 72.5 кг следващия път.', NOW() - INTERVAL '3 hours');
    UPDATE "ProgramAssignments" SET "CommentsSeenAt" = NOW() - INTERVAL '14 days' WHERE "Id" = v_assignment;

    -- 5b. A second, short program that waits for an answer, to accept while showing the app.
    INSERT INTO "Programs" ("UserId", "Name", "Description")
    VALUES (v_trainer, 'Корем за почивните дни', 'Около 20 минути, без уреди.')
    RETURNING "Id" INTO v_program;
    INSERT INTO "Templates" ("UserId", "ProgramId", "Name", "SortOrder", "IsArchived")
    VALUES (v_trainer, v_program, 'Корем', 0, false) RETURNING "Id" INTO v_workout;
    INSERT INTO "TemplateExercises" ("TemplateId", "ExerciseId", "SortOrder", "WorkingSets", "RepMin", "RepMax", "RestSeconds")
    SELECT v_workout, e."Id", w."Order", 3, w."Min", w."Max", 60
    FROM (VALUES (0, 'Crunch', 12, 15), (1, 'Lying leg raise', 10, 12), (2, 'Russian twist', 15, 20), (3, 'Glute bridge', 12, 15)) AS w ("Order", "Name", "Min", "Max")
    JOIN "Exercises" e ON e."OwnerUserId" IS NULL AND e."SeedName" = w."Name";
    INSERT INTO "ProgramAssignments" ("ProgramId", "UserId", "Status", "AssignedAt")
    VALUES (v_program, v_uid, 'Pending', NOW());

    -- 5c. The second account asks to be a trainer, for the administrator to approve while showing the app.
    INSERT INTO "TrainerRequests" ("UserId", "Message", "Status", "CreatedAt")
    SELECT "Id", 'Тренирам двама начинаещи в залата и искам да им съставя програма.', 'Pending', NOW() - INTERVAL '1 day'
    FROM "AspNetUsers" WHERE "Email" = 'student2@plate.local';

    -- 6. 4 weeks of completed sessions (16 workouts of the program and 4 runs) with real double-progression history.
    -- Last completed session is Lower B (v_today - 1), so NextWorkout suggests Upper A today,
    -- and Upper A's last bench press hit 72.5 kg x 8,8,8 -> today's live demo suggests +2.5 kg (75 kg)!
    FOR v_w IN 0..3 LOOP
        -- === Upper A (27, 20, 13, 6 days ago) ===
        v_start := ((v_today - (27 - v_w * 7))::timestamp + TIME '17:30:00') AT TIME ZONE 'Europe/Sofia';
        INSERT INTO "Sessions" ("UserId", "TemplateId", "StartedAt", "EndedAt", "Notes")
        VALUES (
            v_uid, v_tpl_ua, v_start, v_start + INTERVAL '58 minutes',
            CASE v_w
                WHEN 3 THEN 'Стабилна лежанка на 72.5 кг, следващия път 75 кг.'
                WHEN 2 THEN 'Добро темпо, кратки почивки на рамото.'
                ELSE NULL
            END
        ) RETURNING "Id" INTO v_sess_id;

        -- Bench press: W0 70x7,7,6 -> W1 70x8,8,8 -> W2 72.5x6,6,6 -> W3 72.5x8,8,8
        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds")
        VALUES (v_sess_id, v_ex_bench, 0, 6, 8, 3, 1, 2.50, 150) RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId") VALUES
            (v_se_id, 1, 40.00, 10, NULL, true,  v_start + INTERVAL '4 minutes',  gen_random_uuid()),
            (v_se_id, 2, CASE WHEN v_w < 2 THEN 70.00 ELSE 72.50 END, CASE v_w WHEN 0 THEN 7 WHEN 1 THEN 8 WHEN 2 THEN 6 ELSE 8 END, 8.0, false, v_start + INTERVAL '8 minutes',  gen_random_uuid()),
            (v_se_id, 3, CASE WHEN v_w < 2 THEN 70.00 ELSE 72.50 END, CASE v_w WHEN 0 THEN 7 WHEN 1 THEN 8 WHEN 2 THEN 6 ELSE 8 END, 8.5, false, v_start + INTERVAL '11 minutes', gen_random_uuid()),
            (v_se_id, 4, CASE WHEN v_w < 2 THEN 70.00 ELSE 72.50 END, CASE v_w WHEN 0 THEN 6 WHEN 1 THEN 8 WHEN 2 THEN 6 ELSE 8 END, 9.0, false, v_start + INTERVAL '14 minutes', gen_random_uuid());

        -- Barbell row: W0 60x9,9,8 -> W1 60x10,10,10 -> W2 62.5x8,8,8 -> W3 62.5x9,9,9
        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds")
        VALUES (v_sess_id, v_ex_row, 1, 8, 10, 3, 0, 2.50, 120) RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId") VALUES
            (v_se_id, 1, CASE WHEN v_w < 2 THEN 60.00 ELSE 62.50 END, CASE v_w WHEN 0 THEN 9 WHEN 1 THEN 10 WHEN 2 THEN 8 ELSE 9 END, 8.0, false, v_start + INTERVAL '19 minutes', gen_random_uuid()),
            (v_se_id, 2, CASE WHEN v_w < 2 THEN 60.00 ELSE 62.50 END, CASE v_w WHEN 0 THEN 9 WHEN 1 THEN 10 WHEN 2 THEN 8 ELSE 9 END, 8.5, false, v_start + INTERVAL '22 minutes', gen_random_uuid()),
            (v_se_id, 3, CASE WHEN v_w < 2 THEN 60.00 ELSE 62.50 END, CASE v_w WHEN 0 THEN 8 WHEN 1 THEN 10 WHEN 2 THEN 8 ELSE 9 END, 8.5, false, v_start + INTERVAL '25 minutes', gen_random_uuid());

        -- Incline DB press
        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds")
        VALUES (v_sess_id, v_ex_incdb, 2, 8, 12, 3, 0, 2.00, 120) RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId") VALUES
            (v_se_id, 1, CASE WHEN v_w < 3 THEN 22.00 ELSE 24.00 END, CASE v_w WHEN 0 THEN 10 WHEN 1 THEN 11 WHEN 2 THEN 12 ELSE 9 END, 8.0, false, v_start + INTERVAL '30 minutes', gen_random_uuid()),
            (v_se_id, 2, CASE WHEN v_w < 3 THEN 22.00 ELSE 24.00 END, CASE v_w WHEN 0 THEN 10 WHEN 1 THEN 11 WHEN 2 THEN 12 ELSE 9 END, 8.5, false, v_start + INTERVAL '33 minutes', gen_random_uuid()),
            (v_se_id, 3, CASE WHEN v_w < 3 THEN 22.00 ELSE 24.00 END, CASE v_w WHEN 0 THEN  9 WHEN 1 THEN 10 WHEN 2 THEN 12 ELSE 8 END, 9.0, false, v_start + INTERVAL '36 minutes', gen_random_uuid());

        -- Lat pulldown
        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds")
        VALUES (v_sess_id, v_ex_lat, 3, 8, 12, 3, 0, 2.50, 90) RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId") VALUES
            (v_se_id, 1, 55.00 + (v_w / 2) * 2.50, 10 + (v_w % 2) * 2, 8.0, false, v_start + INTERVAL '41 minutes', gen_random_uuid()),
            (v_se_id, 2, 55.00 + (v_w / 2) * 2.50, 10 + (v_w % 2) * 2, 8.5, false, v_start + INTERVAL '43 minutes', gen_random_uuid()),
            (v_se_id, 3, 55.00 + (v_w / 2) * 2.50, 10 + (v_w % 2) * 2, 8.5, false, v_start + INTERVAL '45 minutes', gen_random_uuid());

        -- Lateral raise
        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds")
        VALUES (v_sess_id, v_ex_latr, 4, 12, 15, 3, 0, 1.00, 60) RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId") VALUES
            (v_se_id, 1, 9.00 + (v_w / 2), 13 + (v_w % 2) * 2, 8.0, false, v_start + INTERVAL '49 minutes', gen_random_uuid()),
            (v_se_id, 2, 9.00 + (v_w / 2), 13 + (v_w % 2) * 2, 8.5, false, v_start + INTERVAL '51 minutes', gen_random_uuid()),
            (v_se_id, 3, 9.00 + (v_w / 2), 12 + (v_w % 2) * 2, 9.0, false, v_start + INTERVAL '53 minutes', gen_random_uuid());

        -- Triceps pushdown
        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds")
        VALUES (v_sess_id, v_ex_tri, 5, 10, 12, 3, 0, 2.50, 60) RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId") VALUES
            (v_se_id, 1, 25.00 + (v_w / 2) * 2.50, 11 + (v_w % 2), 8.0, false, v_start + INTERVAL '55 minutes', gen_random_uuid()),
            (v_se_id, 2, 25.00 + (v_w / 2) * 2.50, 11 + (v_w % 2), 8.5, false, v_start + INTERVAL '56 minutes', gen_random_uuid()),
            (v_se_id, 3, 25.00 + (v_w / 2) * 2.50, 10 + (v_w % 2), 9.0, false, v_start + INTERVAL '57 minutes', gen_random_uuid());

        -- === Lower A (25, 18, 11, 4 days ago) ===
        v_start := ((v_today - (25 - v_w * 7))::timestamp + TIME '18:00:00') AT TIME ZONE 'Europe/Sofia';
        INSERT INTO "Sessions" ("UserId", "TemplateId", "StartedAt", "EndedAt", "Notes")
        VALUES (
            v_uid, v_tpl_la, v_start, v_start + INTERVAL '62 minutes',
            CASE v_w WHEN 3 THEN 'Клекът на 95 кг мина чисто, без загуба на техника.' ELSE NULL END
        ) RETURNING "Id" INTO v_sess_id;

        -- Squat: W0 90x6,6,5 -> W1 90x8,8,8 -> W2 92.5x8,8,8 -> W3 95x7,7,6
        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds")
        VALUES (v_sess_id, v_ex_squat, 0, 5, 8, 3, 1, 2.50, 180) RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId") VALUES
            (v_se_id, 1, 60.00, 8, NULL, true,  v_start + INTERVAL '5 minutes',  gen_random_uuid()),
            (v_se_id, 2, CASE v_w WHEN 0 THEN 90.00 WHEN 1 THEN 90.00 WHEN 2 THEN 92.50 ELSE 95.00 END, CASE v_w WHEN 0 THEN 6 WHEN 1 THEN 8 WHEN 2 THEN 8 ELSE 7 END, 8.0, false, v_start + INTERVAL '10 minutes', gen_random_uuid()),
            (v_se_id, 3, CASE v_w WHEN 0 THEN 90.00 WHEN 1 THEN 90.00 WHEN 2 THEN 92.50 ELSE 95.00 END, CASE v_w WHEN 0 THEN 6 WHEN 1 THEN 8 WHEN 2 THEN 8 ELSE 7 END, 8.5, false, v_start + INTERVAL '14 minutes', gen_random_uuid()),
            (v_se_id, 4, CASE v_w WHEN 0 THEN 90.00 WHEN 1 THEN 90.00 WHEN 2 THEN 92.50 ELSE 95.00 END, CASE v_w WHEN 0 THEN 5 WHEN 1 THEN 8 WHEN 2 THEN 8 ELSE 6 END, 9.0, false, v_start + INTERVAL '18 minutes', gen_random_uuid());

        -- Romanian deadlift
        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds")
        VALUES (v_sess_id, v_ex_rdl, 1, 8, 10, 3, 0, 2.50, 150) RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId") VALUES
            (v_se_id, 1, 75.00 + (v_w / 2) * 2.50, 9 + (v_w % 2), 8.0, false, v_start + INTERVAL '24 minutes', gen_random_uuid()),
            (v_se_id, 2, 75.00 + (v_w / 2) * 2.50, 9 + (v_w % 2), 8.0, false, v_start + INTERVAL '27 minutes', gen_random_uuid()),
            (v_se_id, 3, 75.00 + (v_w / 2) * 2.50, 8 + (v_w % 2), 8.5, false, v_start + INTERVAL '30 minutes', gen_random_uuid());

        -- Leg press
        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds")
        VALUES (v_sess_id, v_ex_legp, 2, 10, 12, 3, 0, 5.00, 120) RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId") VALUES
            (v_se_id, 1, 140.00 + v_w * 5.00, 11, 8.0, false, v_start + INTERVAL '36 minutes', gen_random_uuid()),
            (v_se_id, 2, 140.00 + v_w * 5.00, 11, 8.5, false, v_start + INTERVAL '39 minutes', gen_random_uuid()),
            (v_se_id, 3, 140.00 + v_w * 5.00, 10, 8.5, false, v_start + INTERVAL '42 minutes', gen_random_uuid());

        -- Lying leg curl
        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds")
        VALUES (v_sess_id, v_ex_lcurl, 3, 10, 12, 3, 0, 2.50, 90) RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId") VALUES
            (v_se_id, 1, 40.00 + (v_w / 2) * 2.50, 11 + (v_w % 2), 8.0, false, v_start + INTERVAL '46 minutes', gen_random_uuid()),
            (v_se_id, 2, 40.00 + (v_w / 2) * 2.50, 11 + (v_w % 2), 8.5, false, v_start + INTERVAL '48 minutes', gen_random_uuid()),
            (v_se_id, 3, 40.00 + (v_w / 2) * 2.50, 10 + (v_w % 2), 9.0, false, v_start + INTERVAL '50 minutes', gen_random_uuid());

        -- Standing calf raise
        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds")
        VALUES (v_sess_id, v_ex_scalf, 4, 12, 15, 3, 0, 2.50, 60) RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId") VALUES
            (v_se_id, 1, 50.00 + (v_w / 2) * 2.50, 14, 8.0, false, v_start + INTERVAL '53 minutes', gen_random_uuid()),
            (v_se_id, 2, 50.00 + (v_w / 2) * 2.50, 14, 8.5, false, v_start + INTERVAL '55 minutes', gen_random_uuid()),
            (v_se_id, 3, 50.00 + (v_w / 2) * 2.50, 13, 8.5, false, v_start + INTERVAL '57 minutes', gen_random_uuid());

        -- Cable crunch
        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds")
        VALUES (v_sess_id, v_ex_crunch, 5, 12, 15, 3, 0, 2.50, 60) RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId") VALUES
            (v_se_id, 1, 35.00 + (v_w / 2) * 2.50, 14, 8.0, false, v_start + INTERVAL '59 minutes', gen_random_uuid()),
            (v_se_id, 2, 35.00 + (v_w / 2) * 2.50, 14, 8.5, false, v_start + INTERVAL '60 minutes', gen_random_uuid()),
            (v_se_id, 3, 35.00 + (v_w / 2) * 2.50, 13, 8.5, false, v_start + INTERVAL '61 minutes', gen_random_uuid());

        -- === Upper B (24, 17, 10, 3 days ago) ===
        v_start := ((v_today - (24 - v_w * 7))::timestamp + TIME '17:45:00') AT TIME ZONE 'Europe/Sofia';
        INSERT INTO "Sessions" ("UserId", "TemplateId", "StartedAt", "EndedAt", "Notes")
        VALUES (v_uid, v_tpl_ub, v_start, v_start + INTERVAL '54 minutes', NULL)
        RETURNING "Id" INTO v_sess_id;

        -- Overhead press
        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds")
        VALUES (v_sess_id, v_ex_ohp, 0, 6, 8, 3, 1, 2.50, 150) RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId") VALUES
            (v_se_id, 1, 25.00, 10, NULL, true,  v_start + INTERVAL '4 minutes',  gen_random_uuid()),
            (v_se_id, 2, CASE WHEN v_w < 2 THEN 42.50 ELSE 45.00 END, CASE v_w WHEN 0 THEN 7 WHEN 1 THEN 8 WHEN 2 THEN 6 ELSE 7 END, 8.0, false, v_start + INTERVAL '8 minutes',  gen_random_uuid()),
            (v_se_id, 3, CASE WHEN v_w < 2 THEN 42.50 ELSE 45.00 END, CASE v_w WHEN 0 THEN 7 WHEN 1 THEN 8 WHEN 2 THEN 6 ELSE 7 END, 8.5, false, v_start + INTERVAL '11 minutes', gen_random_uuid()),
            (v_se_id, 4, CASE WHEN v_w < 2 THEN 42.50 ELSE 45.00 END, CASE v_w WHEN 0 THEN 6 WHEN 1 THEN 8 WHEN 2 THEN 6 ELSE 7 END, 9.0, false, v_start + INTERVAL '14 minutes', gen_random_uuid());

        -- Pull-up (bodyweight: WeightKg = 0)
        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds")
        VALUES (v_sess_id, v_ex_pullup, 1, 6, 10, 3, 0, 2.50, 120) RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId") VALUES
            (v_se_id, 1, 0.00, 7 + v_w, 8.0, false, v_start + INTERVAL '19 minutes', gen_random_uuid()),
            (v_se_id, 2, 0.00, 7 + v_w, 8.5, false, v_start + INTERVAL '22 minutes', gen_random_uuid()),
            (v_se_id, 3, 0.00, 6 + v_w, 9.0, false, v_start + INTERVAL '25 minutes', gen_random_uuid());

        -- Dumbbell bench press
        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds")
        VALUES (v_sess_id, v_ex_dbbench, 2, 8, 12, 3, 0, 2.00, 120) RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId") VALUES
            (v_se_id, 1, 26.00 + (v_w / 2) * 2.00, 10 + (v_w % 2), 8.0, false, v_start + INTERVAL '30 minutes', gen_random_uuid()),
            (v_se_id, 2, 26.00 + (v_w / 2) * 2.00, 10 + (v_w % 2), 8.5, false, v_start + INTERVAL '33 minutes', gen_random_uuid()),
            (v_se_id, 3, 26.00 + (v_w / 2) * 2.00,  9 + (v_w % 2), 8.5, false, v_start + INTERVAL '36 minutes', gen_random_uuid());

        -- Seated cable row
        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds")
        VALUES (v_sess_id, v_ex_crow, 3, 10, 12, 3, 0, 2.50, 90) RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId") VALUES
            (v_se_id, 1, 52.50 + (v_w / 2) * 2.50, 11, 8.0, false, v_start + INTERVAL '40 minutes', gen_random_uuid()),
            (v_se_id, 2, 52.50 + (v_w / 2) * 2.50, 11, 8.5, false, v_start + INTERVAL '42 minutes', gen_random_uuid()),
            (v_se_id, 3, 52.50 + (v_w / 2) * 2.50, 10, 8.5, false, v_start + INTERVAL '44 minutes', gen_random_uuid());

        -- Face pull
        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds")
        VALUES (v_sess_id, v_ex_face, 4, 12, 15, 3, 0, 2.50, 60) RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId") VALUES
            (v_se_id, 1, 20.00, 14, 7.5, false, v_start + INTERVAL '47 minutes', gen_random_uuid()),
            (v_se_id, 2, 20.00, 14, 8.0, false, v_start + INTERVAL '48 minutes', gen_random_uuid()),
            (v_se_id, 3, 20.00, 14, 8.0, false, v_start + INTERVAL '49 minutes', gen_random_uuid());

        -- Dumbbell curl
        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds")
        VALUES (v_sess_id, v_ex_curl, 5, 10, 12, 3, 0, 1.00, 60) RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId") VALUES
            (v_se_id, 1, 13.00 + (v_w / 2), 11 + (v_w % 2), 8.0, false, v_start + INTERVAL '51 minutes', gen_random_uuid()),
            (v_se_id, 2, 13.00 + (v_w / 2), 11 + (v_w % 2), 8.5, false, v_start + INTERVAL '52 minutes', gen_random_uuid()),
            (v_se_id, 3, 13.00 + (v_w / 2), 10 + (v_w % 2), 9.0, false, v_start + INTERVAL '53 minutes', gen_random_uuid());

        -- === A run with stretching after it (23, 16, 9, 2 days ago), a workout of its own ===
        v_start := ((v_today - (23 - v_w * 7))::timestamp + TIME '09:30:00') AT TIME ZONE 'Europe/Sofia';
        INSERT INTO "Sessions" ("UserId", "TemplateId", "StartedAt", "EndedAt", "Notes")
        VALUES (v_uid, NULL, v_start, v_start + (32 + v_w * 3) * INTERVAL '1 minute', CASE v_w WHEN 3 THEN 'Южният парк, спокойно темпо.' ELSE NULL END)
        RETURNING "Id" INTO v_sess_id;

        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds", "DurationSeconds")
        SELECT v_sess_id, "Id", 0, 8, 12, 1, 0, 2.50, 60, 1500 FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Running' RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId", "DurationSeconds") VALUES
            (v_se_id, 1, 0, 0, NULL, false, v_start + (25 + v_w * 3) * INTERVAL '1 minute', gen_random_uuid(), (25 + v_w * 3) * 60);

        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds", "DurationSeconds")
        SELECT v_sess_id, "Id", 1, 8, 12, 2, 0, 2.50, 30, 45 FROM "Exercises" WHERE "OwnerUserId" IS NULL AND "SeedName" = 'Hamstring stretch' RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId", "DurationSeconds") VALUES
            (v_se_id, 1, 0, 0, NULL, false, v_start + (28 + v_w * 3) * INTERVAL '1 minute', gen_random_uuid(), 45),
            (v_se_id, 2, 0, 0, NULL, false, v_start + (30 + v_w * 3) * INTERVAL '1 minute', gen_random_uuid(), 45);

        -- === Lower B (22, 15, 8, 1 days ago) ===
        v_start := ((v_today - (22 - v_w * 7))::timestamp + TIME '18:10:00') AT TIME ZONE 'Europe/Sofia';
        INSERT INTO "Sessions" ("UserId", "TemplateId", "StartedAt", "EndedAt", "Notes")
        VALUES (
            v_uid, v_tpl_lb, v_start, v_start + INTERVAL '60 minutes',
            CASE v_w WHEN 3 THEN 'Нов личен рекорд на тягата — 115 кг x 6.' ELSE NULL END
        ) RETURNING "Id" INTO v_sess_id;

        -- Deadlift: W0 110x5,5,5 -> W1 110x6,6,6 -> W2 112.5x6,6,6 -> W3 115x6,5,5
        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds")
        VALUES (v_sess_id, v_ex_dead, 0, 5, 6, 3, 1, 2.50, 180) RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId") VALUES
            (v_se_id, 1, 70.00, 6, NULL, true,  v_start + INTERVAL '5 minutes',  gen_random_uuid()),
            (v_se_id, 2, CASE v_w WHEN 0 THEN 110.00 WHEN 1 THEN 110.00 WHEN 2 THEN 112.50 ELSE 115.00 END, CASE v_w WHEN 0 THEN 5 ELSE 6 END, 8.0, false, v_start + INTERVAL '10 minutes', gen_random_uuid()),
            (v_se_id, 3, CASE v_w WHEN 0 THEN 110.00 WHEN 1 THEN 110.00 WHEN 2 THEN 112.50 ELSE 115.00 END, CASE v_w WHEN 0 THEN 5 WHEN 3 THEN 5 ELSE 6 END, 8.5, false, v_start + INTERVAL '14 minutes', gen_random_uuid()),
            (v_se_id, 4, CASE v_w WHEN 0 THEN 110.00 WHEN 1 THEN 110.00 WHEN 2 THEN 112.50 ELSE 115.00 END, CASE v_w WHEN 0 THEN 5 WHEN 3 THEN 5 ELSE 6 END, 9.0, false, v_start + INTERVAL '18 minutes', gen_random_uuid());

        -- Bulgarian split squat
        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds")
        VALUES (v_sess_id, v_ex_bss, 1, 8, 10, 3, 0, 2.00, 120) RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId") VALUES
            (v_se_id, 1, 16.00 + (v_w / 2) * 2.00, 9 + (v_w % 2), 8.0, false, v_start + INTERVAL '24 minutes', gen_random_uuid()),
            (v_se_id, 2, 16.00 + (v_w / 2) * 2.00, 9 + (v_w % 2), 8.5, false, v_start + INTERVAL '27 minutes', gen_random_uuid()),
            (v_se_id, 3, 16.00 + (v_w / 2) * 2.00, 8 + (v_w % 2), 9.0, false, v_start + INTERVAL '30 minutes', gen_random_uuid());

        -- Leg extension
        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds")
        VALUES (v_sess_id, v_ex_legext, 2, 10, 12, 3, 0, 2.50, 90) RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId") VALUES
            (v_se_id, 1, 50.00 + (v_w / 2) * 2.50, 11, 8.0, false, v_start + INTERVAL '35 minutes', gen_random_uuid()),
            (v_se_id, 2, 50.00 + (v_w / 2) * 2.50, 11, 8.5, false, v_start + INTERVAL '37 minutes', gen_random_uuid()),
            (v_se_id, 3, 50.00 + (v_w / 2) * 2.50, 11, 8.5, false, v_start + INTERVAL '39 minutes', gen_random_uuid());

        -- Seated leg curl
        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds")
        VALUES (v_sess_id, v_ex_scurl, 3, 10, 12, 3, 0, 2.50, 90) RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId") VALUES
            (v_se_id, 1, 45.00 + (v_w / 2) * 2.50, 11, 8.0, false, v_start + INTERVAL '43 minutes', gen_random_uuid()),
            (v_se_id, 2, 45.00 + (v_w / 2) * 2.50, 11, 8.5, false, v_start + INTERVAL '45 minutes', gen_random_uuid()),
            (v_se_id, 3, 45.00 + (v_w / 2) * 2.50, 10, 8.5, false, v_start + INTERVAL '47 minutes', gen_random_uuid());

        -- Seated calf raise
        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds")
        VALUES (v_sess_id, v_ex_seatc, 4, 12, 15, 3, 0, 2.50, 60) RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId") VALUES
            (v_se_id, 1, 40.00, 14, 8.0, false, v_start + INTERVAL '51 minutes', gen_random_uuid()),
            (v_se_id, 2, 40.00, 14, 8.5, false, v_start + INTERVAL '53 minutes', gen_random_uuid()),
            (v_se_id, 3, 40.00, 13, 8.5, false, v_start + INTERVAL '55 minutes', gen_random_uuid());

        -- Hanging leg raise
        INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds")
        VALUES (v_sess_id, v_ex_hleg, 5, 10, 15, 3, 0, 2.50, 60) RETURNING "Id" INTO v_se_id;
        INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "Rpe", "IsWarmup", "CompletedAt", "ClientId") VALUES
            (v_se_id, 1, 0.00, 11 + v_w, 8.0, false, v_start + INTERVAL '57 minutes', gen_random_uuid()),
            (v_se_id, 2, 0.00, 11 + v_w, 8.5, false, v_start + INTERVAL '58 minutes', gen_random_uuid()),
            (v_se_id, 3, 0.00, 10 + v_w, 9.0, false, v_start + INTERVAL '59 minutes', gen_random_uuid());
    END LOOP;

    -- 7. 29 daily weigh-ins (v_today - 28 .. v_today) trending smoothly from 82.4 -> 80.7 kg, and the waist each week
    FOR v_d IN 0..28 LOOP
        v_day := v_today - (28 - v_d);
        v_wt  := v_weights[v_d + 1];
        INSERT INTO "Bodyweights" ("UserId", "Date", "WeightKg", "WaistCm")
        VALUES (v_uid, v_day, v_wt, CASE WHEN v_d % 7 = 0 THEN v_waists[v_d / 7 + 1] END);
    END LOOP;

    -- 8. Private Recipe: "Домашна мусака с пуешка кайма" (1670 g raw -> 1350 g cooked)
    INSERT INTO "FoodItems" (
        "OwnerUserId", "AddedByUserId", "Name", "NameBg", "Brand", "Barcode",
        "KcalPer100g", "ProteinPer100g", "CarbsPer100g", "FatPer100g",
        "FiberPer100g", "SaturatedFatPer100g", "DefaultServingGrams",
        "PieceGrams", "PackGrams", "ValuesEstimated", "Unit", "Source", "Category", "Unnamed"
    ) VALUES (
        v_uid, v_uid, 'Домашна мусака с пуешка кайма', 'Домашна мусака с пуешка кайма', NULL, NULL,
        122.04, 10.31, 11.23, 4.05,
        1.30, 1.33, 350.0,
        NULL, NULL, false, 'Grams', 'Recipe', 'Dishes', false
    ) RETURNING "Id" INTO v_recipe_fi;

    INSERT INTO "Recipes" ("FoodItemId", "YieldGrams", "UpdatedAt")
    VALUES (v_recipe_fi, 1350.0, NOW() - INTERVAL '10 days');

    INSERT INTO "RecipeIngredients" (
        "RecipeFoodItemId", "SortOrder", "Description", "Grams", "FoodItemId",
        "KcalPer100g", "ProteinPer100g", "CarbsPer100g", "FatPer100g", "FiberPer100g", "SaturatedFatPer100g"
    ) VALUES
        (v_recipe_fi, 0, 'Картофи',                  800.0, NULL,  77.00,  2.00, 17.50, 0.10, 2.20, 0.03),
        (v_recipe_fi, 1, 'Пуешка кайма',             500.0, NULL, 148.00, 20.00,  0.00, 7.50, 0.00, 2.10),
        (v_recipe_fi, 2, 'Кисело мляко 2%',          250.0, NULL,  48.00,  3.20,  4.30, 2.00, 0.00, 1.40),
        (v_recipe_fi, 3, 'Яйца (2 бр.)',             120.0, NULL, 143.00, 12.60,  0.70, 9.50, 0.00, 3.10);

    -- The values above are those of foods in the database. Without the link the app would show them as AI estimates.
    UPDATE "RecipeIngredients" i
    SET "FoodItemId" = (SELECT MIN(f."Id") FROM "FoodItems" f WHERE f."OwnerUserId" IS NULL AND f."Name" = food.name)
    FROM (VALUES
        ('Картофи',         'Potatoes, flesh and skin, raw'),
        ('Пуешка кайма',    'Turkey, Ground, raw'),
        ('Кисело мляко 2%', 'Българско Кисело Мляко 2%'),
        ('Яйца (2 бр.)',    'Egg, whole, raw, fresh')
    ) AS food (description, name)
    WHERE i."RecipeFoodItemId" = v_recipe_fi AND i."Description" = food.description;

    -- Two of the user's own foods (Settings > Your foods)
    INSERT INTO "FoodItems" (
        "OwnerUserId", "AddedByUserId", "Name", "NameBg",
        "KcalPer100g", "ProteinPer100g", "CarbsPer100g", "FatPer100g", "FiberPer100g", "SaturatedFatPer100g",
        "DefaultServingGrams", "Unit", "Source", "Category"
    ) VALUES
        (v_uid, v_uid, 'Домашна лютеница',            NULL,  96.00,  2.10, 11.80,  4.60, 2.90, 0.60, 40.0, 'Grams', 'Manual', 'SaucesAndSpices'),
        (v_uid, v_uid, 'Протеинови топчета с фурми', NULL, 372.00, 21.50, 41.00, 13.20, 6.40, 2.80, 30.0, 'Grams', 'Manual', 'SweetsAndSnacks');

    -- 9. Saved meals (2 Bulgarian meals for one-tap logging)
    INSERT INTO "SavedMeals" ("UserId", "Name", "CreatedAt")
    VALUES (v_uid, 'Закуска с овес и протеин', NOW() - INTERVAL '20 days') RETURNING "Id" INTO v_sm1;
    INSERT INTO "SavedMealItems" (
        "SavedMealId", "SortOrder", "Description", "Grams", "Unit",
        "Kcal", "ProteinG", "CarbsG", "FatG", "FiberG", "SaturatedFatG", "FoodItemId", "Source"
    ) VALUES
        (v_sm1, 0, 'Овесени ядки',            80.0, 'Grams', 303.2, 10.6, 53.0, 5.5, 8.5, 1.0, NULL, 'Search'),
        (v_sm1, 1, 'Суроватъчен протеин',     30.0, 'Grams', 117.0, 24.0,  2.1, 1.5, 0.0, 0.6, NULL, 'Search'),
        (v_sm1, 2, 'Банан',                  120.0, 'Grams', 106.8,  1.3, 27.4, 0.4, 3.1, 0.1, NULL, 'Search'),
        (v_sm1, 3, 'Кисело мляко 2%',        200.0, 'Grams',  96.0,  6.4,  8.6, 4.0, 0.0, 2.8, NULL, 'Barcode');

    INSERT INTO "SavedMeals" ("UserId", "Name", "CreatedAt")
    VALUES (v_uid, 'Пиле с ориз и салата', NOW() - INTERVAL '18 days') RETURNING "Id" INTO v_sm2;
    INSERT INTO "SavedMealItems" (
        "SavedMealId", "SortOrder", "Description", "Grams", "Unit",
        "Kcal", "ProteinG", "CarbsG", "FatG", "FiberG", "SaturatedFatG", "FoodItemId", "Source"
    ) VALUES
        (v_sm2, 0, 'Пилешко филе на скара',  200.0, 'Grams', 330.0, 62.0,  0.0, 7.2, 0.0, 2.0, NULL, 'Search'),
        (v_sm2, 1, 'Варен бял ориз',         220.0, 'Grams', 286.0,  5.9, 61.6, 0.7, 0.9, 0.2, NULL, 'Search'),
        (v_sm2, 2, 'Шопска салата',          200.0, 'Grams', 164.0,  6.2,  8.4, 11.8, 2.8, 4.6, NULL, 'Manual');

    -- 10. 28 full past days of FoodLog (averaging ~2210 kcal, ~178 g protein)
    FOR v_d IN 1..28 LOOP
        v_day := v_today - v_d;
        v_kcal_var := ((v_d % 5) - 2) * 35.0;  -- -70 .. +70 kcal natural day-to-day variation
        v_prot_var := ((v_d % 3) - 1) * 4.0;
        v_carb_var := ((v_d % 5) - 2) * 7.0;
        v_fat_var  := ((v_d % 3) - 1) * 2.0;

        -- Breakfast (~623 kcal)
        INSERT INTO "FoodLog" (
            "UserId", "Date", "Meal", "Description", "Grams", "Unit",
            "Kcal", "ProteinG", "CarbsG", "FatG", "FiberG", "SaturatedFatG",
            "FoodItemId", "Source", "CreatedAt"
        ) VALUES
            (v_uid, v_day, 'Breakfast', 'Овесени ядки', 80.0, 'Grams',
             303.2, 10.6, 53.0, 5.5, 8.5, 1.0, NULL, 'Search',
             (v_day::timestamp + TIME '08:15:00') AT TIME ZONE 'Europe/Sofia'),
            (v_uid, v_day, 'Breakfast', 'Суроватъчен протеин', 30.0, 'Grams',
             117.0, 24.0, 2.1, 1.5, 0.0, 0.6, NULL, 'Search',
             (v_day::timestamp + TIME '08:15:30') AT TIME ZONE 'Europe/Sofia'),
            (v_uid, v_day, 'Breakfast', 'Банан', 120.0, 'Grams',
             106.8, 1.3, 27.4, 0.4, 3.1, 0.1, NULL, 'Search',
             (v_day::timestamp + TIME '08:16:00') AT TIME ZONE 'Europe/Sofia'),
            (v_uid, v_day, 'Breakfast', 'Кисело мляко 2%', 200.0, 'Grams',
             96.0, 6.4, 8.6, 4.0, 0.0, 2.8, NULL, 'Barcode',
             (v_day::timestamp + TIME '08:16:30') AT TIME ZONE 'Europe/Sofia');

        -- Lunch (~780 kcal)
        INSERT INTO "FoodLog" (
            "UserId", "Date", "Meal", "Description", "Grams", "Unit",
            "Kcal", "ProteinG", "CarbsG", "FatG", "FiberG", "SaturatedFatG",
            "FoodItemId", "Source", "CreatedAt"
        ) VALUES
            (v_uid, v_day, 'Lunch', 'Пилешко филе на скара', 200.0, 'Grams',
             330.0, 62.0, 0.0, 7.2, 0.0, 2.0, NULL, 'Search',
             (v_day::timestamp + TIME '13:10:00') AT TIME ZONE 'Europe/Sofia'),
            (v_uid, v_day, 'Lunch', 'Варен бял ориз', 220.0, 'Grams',
             286.0 + v_kcal_var, 5.9, 61.6 + v_carb_var, 0.7, 0.9, 0.2, NULL, 'Search',
             (v_day::timestamp + TIME '13:10:30') AT TIME ZONE 'Europe/Sofia'),
            (v_uid, v_day, 'Lunch', 'Шопска салата', 200.0, 'Grams',
             164.0, 6.2, 8.4, 11.8, 2.8, 4.6, NULL, 'Manual',
             (v_day::timestamp + TIME '13:11:00') AT TIME ZONE 'Europe/Sofia');

        -- Snack (~260 kcal)
        INSERT INTO "FoodLog" (
            "UserId", "Date", "Meal", "Description", "Grams", "Unit",
            "Kcal", "ProteinG", "CarbsG", "FatG", "FiberG", "SaturatedFatG",
            "FoodItemId", "Source", "CreatedAt"
        ) VALUES
            (v_uid, v_day, 'Snack', 'Извара нискомаслена', 150.0, 'Grams',
             126.0, 18.0 + v_prot_var, 4.5, 3.0, 0.0, 1.8, NULL, 'Barcode',
             (v_day::timestamp + TIME '16:30:00') AT TIME ZONE 'Europe/Sofia'),
            (v_uid, v_day, 'Snack', 'Ябълка и сурови бадеми', 150.0, 'Grams',
             135.0, 3.2, 18.5, 6.0 + v_fat_var, 4.4, 0.5, NULL, 'Ai',
             (v_day::timestamp + TIME '16:31:00') AT TIME ZONE 'Europe/Sofia');

        -- Dinner (~550 kcal; alternate with homemade recipe on even days)
        IF v_d % 2 = 0 THEN
            INSERT INTO "FoodLog" (
                "UserId", "Date", "Meal", "Description", "Grams", "Unit",
                "Kcal", "ProteinG", "CarbsG", "FatG", "FiberG", "SaturatedFatG",
                "FoodItemId", "Source", "CreatedAt"
            ) VALUES
                (v_uid, v_day, 'Dinner', 'Домашна мусака с пуешка кайма', 400.0, 'Grams',
                 488.2, 41.2, 44.9, 16.2, 5.2, 5.3, v_recipe_fi, 'Search',
                 (v_day::timestamp + TIME '20:00:00') AT TIME ZONE 'Europe/Sofia'),
                (v_uid, v_day, 'Dinner', 'Зелена салата с краставици', 180.0, 'Grams',
                 62.0, 2.0, 6.2, 3.4, 3.1, 0.5, NULL, 'Manual',
                 (v_day::timestamp + TIME '20:01:00') AT TIME ZONE 'Europe/Sofia');
        ELSE
            INSERT INTO "FoodLog" (
                "UserId", "Date", "Meal", "Description", "Grams", "Unit",
                "Kcal", "ProteinG", "CarbsG", "FatG", "FiberG", "SaturatedFatG",
                "FoodItemId", "Source", "CreatedAt"
            ) VALUES
                (v_uid, v_day, 'Dinner', 'Сьомга на фурна с картофи', 350.0, 'Grams',
                 545.0, 38.5, 36.0, 26.5, 4.5, 4.8, NULL, 'Ai',
                 (v_day::timestamp + TIME '20:05:00') AT TIME ZONE 'Europe/Sofia');
        END IF;
    END LOOP;

    -- Today: Breakfast + Lunch already logged (~1403 kcal), leaving room for live Dinner demo!
    INSERT INTO "FoodLog" (
        "UserId", "Date", "Meal", "Description", "Grams", "Unit",
        "Kcal", "ProteinG", "CarbsG", "FatG", "FiberG", "SaturatedFatG",
        "FoodItemId", "Source", "CreatedAt"
    ) VALUES
        (v_uid, v_today, 'Breakfast', 'Овесени ядки', 80.0, 'Grams',
         303.2, 10.6, 53.0, 5.5, 8.5, 1.0, NULL, 'Search',
         (v_today::timestamp + TIME '08:10:00') AT TIME ZONE 'Europe/Sofia'),
        (v_uid, v_today, 'Breakfast', 'Суроватъчен протеин', 30.0, 'Grams',
         117.0, 24.0, 2.1, 1.5, 0.0, 0.6, NULL, 'Search',
         (v_today::timestamp + TIME '08:10:30') AT TIME ZONE 'Europe/Sofia'),
        (v_uid, v_today, 'Breakfast', 'Банан', 120.0, 'Grams',
         106.8, 1.3, 27.4, 0.4, 3.1, 0.1, NULL, 'Search',
         (v_today::timestamp + TIME '08:11:00') AT TIME ZONE 'Europe/Sofia'),
        (v_uid, v_today, 'Breakfast', 'Кисело мляко 2%', 200.0, 'Grams',
         96.0, 6.4, 8.6, 4.0, 0.0, 2.8, NULL, 'Barcode',
         (v_today::timestamp + TIME '08:11:30') AT TIME ZONE 'Europe/Sofia'),
        (v_uid, v_today, 'Lunch', 'Пилешко филе на скара', 200.0, 'Grams',
         330.0, 62.0, 0.0, 7.2, 0.0, 2.0, NULL, 'Search',
         (v_today::timestamp + TIME '13:05:00') AT TIME ZONE 'Europe/Sofia'),
        (v_uid, v_today, 'Lunch', 'Варен бял ориз', 220.0, 'Grams',
         286.0, 5.9, 61.6, 0.7, 0.9, 0.2, NULL, 'Search',
         (v_today::timestamp + TIME '13:05:30') AT TIME ZONE 'Europe/Sofia'),
        (v_uid, v_today, 'Lunch', 'Шопска салата', 200.0, 'Grams',
         164.0, 6.2, 8.4, 11.8, 2.8, 4.6, NULL, 'Manual',
         (v_today::timestamp + TIME '13:06:00') AT TIME ZONE 'Europe/Sofia');

    -- 11. The weekly MaintenanceEstimates of the first four weeks, as the app calculates them from the food and weight above.
    -- Leaving today uncalculated means the very first visit to /today runs Plate's real
    -- AdaptiveMaintenance.Calculate engine and automatically snapshots NutritionTargetDays!
    INSERT INTO "MaintenanceEstimates" (
        "UserId", "CalculatedOn", "EstimatedTdeeKcal", "TargetKcal", "TargetProteinG",
        "TrendWeightKg", "DaysOfData", "LoggingCompleteness", "Method", "LowConfidence"
    ) VALUES
        (v_uid, v_today - 28, 2760, 2307, 180, 82.40,  0, 0.000, 'Initial',  false),
        (v_uid, v_today - 21, 2760, 2308, 180, 82.25,  7, 1.000, 'Initial',  false),
        (v_uid, v_today - 14, 2667, 2216, 180, 81.93, 14, 1.000, 'Adaptive', false),
        (v_uid, v_today -  7, 2621, 2172, 180, 81.56, 21, 1.000, 'Adaptive', false);

    -- 12. The other demo accounts only skip the first-run setup.
    UPDATE "Profiles"
    SET "Theme" = 'Light', "Language" = 'Bulgarian', "OnboardedAt" = NOW(), "ChangelogSeenAt" = NOW()
    WHERE "UserId" = ANY (v_accounts) AND "UserId" <> v_uid;
    UPDATE "Profiles" SET "DisplayName" = 'Елена' WHERE "UserId" = (SELECT "Id" FROM "AspNetUsers" WHERE "Email" = 'admin@plate.local');
END $$;

-- 13. The ten more people: a profile, and a weigh-in every other day for four weeks.
CREATE TEMP TABLE demo_ids ON COMMIT DROP AS
SELECT p.*, u."Id" AS id, (now() AT TIME ZONE 'Europe/Sofia')::date AS today
FROM demo_people p JOIN "AspNetUsers" u ON u."Email" = p.login || '@plate.local';

UPDATE "Profiles"
SET "HeightCm" = p.height, "Sex" = p.sex, "BirthYear" = p.born, "ActivityLevel" = 'LowActive',
    "Goal" = CASE WHEN p.weekly <= -0.2 THEN 'Cut' WHEN p.weekly >= 0.1 THEN 'Bulk' ELSE 'Maintain' END,
    "TargetRatePercentPerWeek" = CASE WHEN p.weekly <= -0.2 THEN 0.5 WHEN p.weekly >= 0.1 THEN 0.2 ELSE 0 END,
    "GoalChangedOn" = p.today - 28,
    "CutStartedOn" = CASE WHEN p.weekly <= -0.2 THEN p.today - 28 END,
    "WeeklySummaryEnabled" = false
FROM demo_ids p WHERE "UserId" = p.id;

INSERT INTO "Bodyweights" ("UserId", "Date", "WeightKg")
SELECT p.id, p.today - 28 + d, round((p.weight + p.weekly * d / 7 + (d * 5 % 7 - 3) * 0.1)::numeric, 1)
FROM demo_ids p CROSS JOIN generate_series(0, 28, 2) AS d;

-- Ivan was approved as a trainer before the four weeks.
INSERT INTO "AspNetUserRoles" ("UserId", "RoleId")
SELECT p.id, r."Id" FROM demo_ids p JOIN "AspNetRoles" r ON r."Name" = 'Trainer' WHERE p.login = 'ivan';
INSERT INTO "TrainerRequests" ("UserId", "Message", "Status", "CreatedAt", "DecidedAt")
SELECT id, 'Водя силови тренировки от осем години.', 'Approved', now() - INTERVAL '41 days', now() - INTERVAL '40 days' FROM demo_ids WHERE login = 'ivan';

-- 14. Ten more programs. An exercise has sets, a range of reps and rest, or sets and seconds when it is timed.
CREATE TEMP TABLE demo_programs ON COMMIT DROP AS
SELECT * FROM (VALUES
    ('trainer', 'Цяло тяло за начинаещи',   'Три тренировки седмично, като A и B се редуват. Започни леко и увеличавай тежестта, когато направиш всички повторения.'),
    ('trainer', 'Бутане, дърпане, крака',   'Три или шест тренировки седмично, в този ред.'),
    ('trainer', 'Седалище и крака',         'Две тренировки седмично с поне два дни между тях.'),
    ('trainer', 'Вкъщи с дъмбели',          'Нужни са само чифт дъмбели и постелка.'),
    ('trainer', 'Подготовка за 5 км',       'Два пъти седмично. Темпото е такова, че да можеш да говориш, докато бягаш.'),
    ('trainer', 'Разтягане за всеки ден',   'Десетина минути вечер или след тренировка.'),
    ('ivan',    'Сила с основни движения',  'Три тренировки седмично. Почивай пълното време между сериите.'),
    ('ivan',    'Гръб и стойка',            'Веднъж или два пъти седмично, след основната тренировка.'),
    ('ivan',    'Кондиция на уреди',        'Една тренировка с различни уреди без почивка между тях.'),
    ('ivan',    'Ръце и рамене',            NULL)
) AS p (trainer, name, description);

CREATE TEMP TABLE demo_exercises ON COMMIT DROP AS
SELECT * FROM (VALUES
    ('Цяло тяло за начинаещи', 0, 'Цяло тяло A', 0, 'Leg press', 3, 10, 12, 120, NULL::int),
    ('Цяло тяло за начинаещи', 0, 'Цяло тяло A', 1, 'Machine chest press', 3, 10, 12, 90, NULL),
    ('Цяло тяло за начинаещи', 0, 'Цяло тяло A', 2, 'Lat pulldown', 3, 10, 12, 90, NULL),
    ('Цяло тяло за начинаещи', 0, 'Цяло тяло A', 3, 'Crunch', 3, 12, 15, 60, NULL),
    ('Цяло тяло за начинаещи', 1, 'Цяло тяло B', 0, 'Goblet squat', 3, 10, 12, 120, NULL),
    ('Цяло тяло за начинаещи', 1, 'Цяло тяло B', 1, 'Seated dumbbell shoulder press', 3, 10, 12, 90, NULL),
    ('Цяло тяло за начинаещи', 1, 'Цяло тяло B', 2, 'Seated cable row', 3, 10, 12, 90, NULL),
    ('Цяло тяло за начинаещи', 1, 'Цяло тяло B', 3, 'Back extension', 3, 12, 15, 60, NULL),
    ('Бутане, дърпане, крака', 0, 'Бутане', 0, 'Bench press', 4, 6, 8, 150, NULL),
    ('Бутане, дърпане, крака', 0, 'Бутане', 1, 'Overhead press', 3, 8, 10, 120, NULL),
    ('Бутане, дърпане, крака', 0, 'Бутане', 2, 'Lateral raise', 3, 12, 15, 60, NULL),
    ('Бутане, дърпане, крака', 0, 'Бутане', 3, 'Triceps pushdown', 3, 10, 12, 60, NULL),
    ('Бутане, дърпане, крака', 1, 'Дърпане', 0, 'Barbell row', 4, 6, 8, 150, NULL),
    ('Бутане, дърпане, крака', 1, 'Дърпане', 1, 'Lat pulldown', 3, 8, 12, 90, NULL),
    ('Бутане, дърпане, крака', 1, 'Дърпане', 2, 'Face pull', 3, 12, 15, 60, NULL),
    ('Бутане, дърпане, крака', 1, 'Дърпане', 3, 'Dumbbell curl', 3, 10, 12, 60, NULL),
    ('Бутане, дърпане, крака', 2, 'Крака', 0, 'Squat', 4, 6, 8, 180, NULL),
    ('Бутане, дърпане, крака', 2, 'Крака', 1, 'Romanian deadlift', 3, 8, 10, 150, NULL),
    ('Бутане, дърпане, крака', 2, 'Крака', 2, 'Leg extension', 3, 10, 12, 90, NULL),
    ('Бутане, дърпане, крака', 2, 'Крака', 3, 'Standing calf raise', 3, 12, 15, 60, NULL),
    ('Седалище и крака', 0, 'Седалище', 0, 'Hip thrust', 4, 8, 10, 150, NULL),
    ('Седалище и крака', 0, 'Седалище', 1, 'Bulgarian split squat', 3, 8, 10, 120, NULL),
    ('Седалище и крака', 0, 'Седалище', 2, 'Hip abduction machine', 3, 12, 15, 60, NULL),
    ('Седалище и крака', 0, 'Седалище', 3, 'Back extension', 3, 12, 15, 60, NULL),
    ('Седалище и крака', 1, 'Бедра', 0, 'Leg press', 4, 8, 10, 150, NULL),
    ('Седалище и крака', 1, 'Бедра', 1, 'Seated leg curl', 3, 10, 12, 90, NULL),
    ('Седалище и крака', 1, 'Бедра', 2, 'Dumbbell lunge', 3, 10, 12, 90, NULL),
    ('Седалище и крака', 1, 'Бедра', 3, 'Seated calf raise', 3, 12, 15, 60, NULL),
    ('Вкъщи с дъмбели', 0, 'Вкъщи A', 0, 'Goblet squat', 3, 12, 15, 90, NULL),
    ('Вкъщи с дъмбели', 0, 'Вкъщи A', 1, 'Push-up', 3, 8, 15, 90, NULL),
    ('Вкъщи с дъмбели', 0, 'Вкъщи A', 2, 'Dumbbell row', 3, 10, 12, 90, NULL),
    ('Вкъщи с дъмбели', 0, 'Вкъщи A', 3, 'Crunch', 3, 12, 15, 60, NULL),
    ('Вкъщи с дъмбели', 1, 'Вкъщи B', 0, 'Dumbbell Romanian deadlift', 3, 10, 12, 90, NULL),
    ('Вкъщи с дъмбели', 1, 'Вкъщи B', 1, 'Seated dumbbell shoulder press', 3, 10, 12, 90, NULL),
    ('Вкъщи с дъмбели', 1, 'Вкъщи B', 2, 'Hammer curl', 3, 10, 12, 60, NULL),
    ('Вкъщи с дъмбели', 1, 'Вкъщи B', 3, 'Glute bridge', 3, 12, 15, 60, NULL),
    ('Подготовка за 5 км', 0, 'Бягане с ходене', 0, 'Brisk walking', 1, 8, 12, 0, 300),
    ('Подготовка за 5 км', 0, 'Бягане с ходене', 1, 'Running', 4, 8, 12, 90, 300),
    ('Подготовка за 5 км', 0, 'Бягане с ходене', 2, 'Hamstring stretch', 2, 8, 12, 30, 45),
    ('Подготовка за 5 км', 0, 'Бягане с ходене', 3, 'Calf stretch', 2, 8, 12, 30, 45),
    ('Разтягане за всеки ден', 0, 'Разтягане', 0, 'Cat-cow', 2, 8, 12, 30, 60),
    ('Разтягане за всеки ден', 0, 'Разтягане', 1, 'Hip flexor stretch', 2, 8, 12, 30, 45),
    ('Разтягане за всеки ден', 0, 'Разтягане', 2, 'Hamstring stretch', 2, 8, 12, 30, 45),
    ('Разтягане за всеки ден', 0, 'Разтягане', 3, 'Chest stretch', 2, 8, 12, 30, 45),
    ('Сила с основни движения', 0, 'Клек', 0, 'Squat', 5, 4, 5, 180, NULL),
    ('Сила с основни движения', 0, 'Клек', 1, 'Leg press', 3, 8, 10, 120, NULL),
    ('Сила с основни движения', 0, 'Клек', 2, 'Seated leg curl', 3, 8, 10, 90, NULL),
    ('Сила с основни движения', 0, 'Клек', 3, 'Hanging knee raise', 3, 10, 15, 60, NULL),
    ('Сила с основни движения', 1, 'Лежанка', 0, 'Bench press', 5, 4, 5, 180, NULL),
    ('Сила с основни движения', 1, 'Лежанка', 1, 'Incline dumbbell press', 3, 8, 10, 120, NULL),
    ('Сила с основни движения', 1, 'Лежанка', 2, 'Barbell row', 4, 6, 8, 150, NULL),
    ('Сила с основни движения', 1, 'Лежанка', 3, 'Skull crusher', 3, 8, 10, 90, NULL),
    ('Сила с основни движения', 2, 'Тяга', 0, 'Deadlift', 4, 3, 5, 210, NULL),
    ('Сила с основни движения', 2, 'Тяга', 1, 'Overhead press', 4, 5, 6, 150, NULL),
    ('Сила с основни движения', 2, 'Тяга', 2, 'Lat pulldown', 3, 8, 10, 90, NULL),
    ('Сила с основни движения', 2, 'Тяга', 3, 'Barbell curl', 3, 8, 10, 90, NULL),
    ('Гръб и стойка', 0, 'Гръб и стойка', 0, 'Chest-supported row', 3, 10, 12, 90, NULL),
    ('Гръб и стойка', 0, 'Гръб и стойка', 1, 'Face pull', 3, 12, 15, 60, NULL),
    ('Гръб и стойка', 0, 'Гръб и стойка', 2, 'Back extension', 3, 12, 15, 60, NULL),
    ('Гръб и стойка', 0, 'Гръб и стойка', 3, 'Chest stretch', 2, 8, 12, 30, 45),
    ('Кондиция на уреди', 0, 'Уреди', 0, 'Rowing machine', 1, 8, 12, 0, 480),
    ('Кондиция на уреди', 0, 'Уреди', 1, 'Exercise bike', 1, 8, 12, 0, 600),
    ('Кондиция на уреди', 0, 'Уреди', 2, 'Stair climber', 1, 8, 12, 0, 360),
    ('Кондиция на уреди', 0, 'Уреди', 3, 'Elliptical trainer', 1, 8, 12, 0, 600),
    ('Ръце и рамене', 0, 'Ръце и рамене', 0, 'Seated dumbbell shoulder press', 3, 8, 10, 120, NULL),
    ('Ръце и рамене', 0, 'Ръце и рамене', 1, 'Lateral raise', 4, 12, 15, 60, NULL),
    ('Ръце и рамене', 0, 'Ръце и рамене', 2, 'Barbell curl', 3, 8, 10, 90, NULL),
    ('Ръце и рамене', 0, 'Ръце и рамене', 3, 'Triceps pushdown', 3, 10, 12, 60, NULL)
) AS e (program, "order", workout, place, exercise, sets, rep_min, rep_max, rest, seconds);
INSERT INTO "Programs" ("UserId", "Name", "Description")
SELECT u."Id", p.name, p.description FROM demo_programs p JOIN "AspNetUsers" u ON u."Email" = p.trainer || '@plate.local';

INSERT INTO "Templates" ("UserId", "ProgramId", "Name", "SortOrder", "IsArchived")
SELECT DISTINCT g."UserId", g."Id", e.workout, e."order", false
FROM demo_exercises e JOIN "Programs" g ON g."Name" = e.program
JOIN "AspNetUsers" u ON u."Id" = g."UserId" AND u."Email" IN ('trainer@plate.local', 'ivan@plate.local');

-- A name the shared library doesn't have would leave a workout short, so it stops the script instead: ExerciseId can't be null.
INSERT INTO "TemplateExercises" ("TemplateId", "ExerciseId", "SortOrder", "WorkingSets", "RepMin", "RepMax", "RestSeconds", "DurationSeconds")
SELECT t."Id", x."Id", e.place, e.sets, e.rep_min, e.rep_max, e.rest, e.seconds
FROM demo_exercises e
JOIN "Programs" g ON g."Name" = e.program
JOIN "AspNetUsers" u ON u."Id" = g."UserId" AND u."Email" IN ('trainer@plate.local', 'ivan@plate.local')
JOIN "Templates" t ON t."ProgramId" = g."Id" AND t."Name" = e.workout
LEFT JOIN "Exercises" x ON x."OwnerUserId" IS NULL AND x."SeedName" = e.exercise;

-- 15. Who has which program, and how many of its workouts they have done. Accepting copies the workouts, as in the app.
DO $$
DECLARE
    v_given   record;
    v_id      int;
    v_first   int;
    v_n       int;
    v_plan    int;
    v_start   timestamptz;
    v_session int;
BEGIN
    FOR v_given IN
        SELECT a.*, g."Id" AS program_id, p.id AS user_id, p.sex, p.weight, p.today
        FROM (VALUES
            ('Горна и долна част, 4 дни', 'nikolay',   'Accepted', 11, TIME '07:10'),
            ('Горна и долна част, 4 дни', 'viktoria',  'Pending',   0, NULL),
            ('Корем за почивните дни',    'raya',      'Accepted',  6, TIME '20:00'),
            ('Корем за почивните дни',    'kristina',  'Declined',  0, NULL),
            ('Цяло тяло за начинаещи',    'yoana',     'Accepted',  9, TIME '18:30'),
            ('Цяло тяло за начинаещи',    'desislava', 'Accepted',  7, TIME '08:00'),
            ('Бутане, дърпане, крака',    'martin',    'Accepted', 12, TIME '16:45'),
            ('Бутане, дърпане, крака',    'stefan',    'Declined',  0, NULL),
            ('Седалище и крака',          'kristina',  'Accepted',  8, TIME '19:15'),
            ('Седалище и крака',          'raya',      'Pending',   0, NULL),
            ('Вкъщи с дъмбели',           'viktoria',  'Accepted', 10, TIME '06:50'),
            ('Подготовка за 5 км',        'desislava', 'Accepted',  5, TIME '18:00'),
            ('Подготовка за 5 км',        'stefan',    'Pending',   0, NULL),
            ('Разтягане за всеки ден',    'yoana',     'Accepted', 14, TIME '21:30'),
            ('Сила с основни движения',   'petar',     'Accepted', 10, TIME '17:20'),
            ('Сила с основни движения',   'stefan',    'Accepted',  8, TIME '12:15'),
            ('Гръб и стойка',             'petar',     'Accepted',  4, TIME '09:30'),
            ('Гръб и стойка',             'nikolay',   'Pending',   0, NULL),
            ('Кондиция на уреди',         'martin',    'Pending',   0, NULL),
            ('Ръце и рамене',             'petar',     'Declined',  0, NULL)
        ) AS a (program, login, status, done, at)
        JOIN demo_ids p ON p.login = a.login
        JOIN "Programs" g ON g."Name" = a.program
        JOIN "AspNetUsers" u ON u."Id" = g."UserId" AND u."Email" IN ('trainer@plate.local', 'ivan@plate.local')
        ORDER BY a.login, a.done DESC
    LOOP
        INSERT INTO "ProgramAssignments" ("ProgramId", "UserId", "Status", "AssignedAt", "RespondedAt")
        VALUES (v_given.program_id, v_given.user_id, v_given.status,
            now() - CASE v_given.status WHEN 'Pending' THEN INTERVAL '2 days' ELSE INTERVAL '30 days' END,
            CASE WHEN v_given.status <> 'Pending' THEN now() - INTERVAL '29 days' END)
        RETURNING "Id" INTO v_id;
        CONTINUE WHEN v_given.status <> 'Accepted';

        SELECT coalesce(max("SortOrder") + 1, 0) INTO v_first FROM "Templates" WHERE "UserId" = v_given.user_id;
        INSERT INTO "Templates" ("UserId", "AssignmentId", "Name", "SortOrder", "IsArchived")
        SELECT v_given.user_id, v_id, "Name", v_first + "SortOrder", false FROM "Templates" WHERE "ProgramId" = v_given.program_id;
        GET DIAGNOSTICS v_n = ROW_COUNT;
        INSERT INTO "TemplateExercises" ("TemplateId", "ExerciseId", "SortOrder", "WorkingSets", "RepMin", "RepMax", "RestSeconds", "DurationSeconds")
        SELECT copy."Id", e."ExerciseId", e."SortOrder", e."WorkingSets", e."RepMin", e."RepMax", e."RestSeconds", e."DurationSeconds"
        FROM "Templates" t
        JOIN "Templates" copy ON copy."AssignmentId" = v_id AND copy."Name" = t."Name"
        JOIN "TemplateExercises" e ON e."TemplateId" = t."Id"
        WHERE t."ProgramId" = v_given.program_id;

        -- The workouts in turn, spread over the four weeks up to yesterday.
        FOR v_w IN 0 .. v_given.done - 1 LOOP
            SELECT "Id" INTO v_plan FROM "Templates" WHERE "AssignmentId" = v_id ORDER BY "SortOrder" OFFSET v_w % v_n LIMIT 1;
            v_start := ((v_given.today - 1 - (v_given.done - 1 - v_w) * 27 / v_given.done)::timestamp + v_given.at) AT TIME ZONE 'Europe/Sofia';
            INSERT INTO "Sessions" ("UserId", "TemplateId", "StartedAt", "EndedAt")
            SELECT v_given.user_id, v_plan, v_start,
                v_start + INTERVAL '5 minutes' + sum("WorkingSets" * ("RestSeconds" + coalesce("DurationSeconds", 45))) * INTERVAL '1 second'
            FROM "TemplateExercises" WHERE "TemplateId" = v_plan
            RETURNING "Id" INTO v_session;
            INSERT INTO "SessionExercises" ("SessionId", "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", "WarmupSlots", "WeightIncrementKg", "RestSeconds", "DurationSeconds")
            SELECT v_session, "ExerciseId", "SortOrder", "RepMin", "RepMax", "WorkingSets", 0, 2.5, "RestSeconds", "DurationSeconds"
            FROM "TemplateExercises" WHERE "TemplateId" = v_plan;

            -- The weight is a share of the person's own, by what the exercise is done with, and goes up every few workouts.
            INSERT INTO "Sets" ("SessionExerciseId", "SetNumber", "WeightKg", "Reps", "IsWarmup", "CompletedAt", "ClientId", "DurationSeconds")
            SELECT e."Id", n,
                CASE WHEN e."DurationSeconds" IS NOT NULL OR x."Equipment" = 'Bodyweight' THEN 0
                     ELSE 2.5 * (v_w / 4 + greatest(1, round(v_given.weight * CASE v_given.sex WHEN 'Female' THEN 0.7 ELSE 1 END * CASE x."Equipment"
                         WHEN 'Barbell' THEN CASE WHEN x."PrimaryMuscle" IN ('Quads', 'Hamstrings', 'Glutes', 'Back') THEN 0.8 WHEN x."PrimaryMuscle" = 'Chest' THEN 0.65 ELSE 0.35 END
                         WHEN 'Machine' THEN 0.6 WHEN 'Cable' THEN 0.4 ELSE CASE x."SeedName" WHEN 'Lateral raise' THEN 0.06 ELSE 0.15 END END / 2.5))) END,
                CASE WHEN e."DurationSeconds" IS NOT NULL THEN 0 ELSE greatest(e."RepMin", e."RepMax" - n + v_w % 2) END,
                false, v_start + (e."SortOrder" * 12 + n * 3) * INTERVAL '1 minute', gen_random_uuid(), e."DurationSeconds"
            FROM "SessionExercises" e
            JOIN "Exercises" x ON x."Id" = e."ExerciseId"
            CROSS JOIN generate_series(1, e."WorkingSets") AS n
            WHERE e."SessionId" = v_session;
        END LOOP;
    END LOOP;
END $$;

-- 16. What the trainers wrote about these programs: to everyone with the program, or to one person. Nothing about the
-- programs of the demo account, which would see it as new.
INSERT INTO "ProgramComments" ("ProgramId", "AssignmentId", "Text", "CreatedAt")
SELECT g."Id", a."Id", c.text, now() - c.days * INTERVAL '1 day'
FROM (VALUES
    ('Цяло тяло за начинаещи',  NULL,        'Ако пропуснеш тренировка, продължи със следващата по ред.', 26),
    ('Цяло тяло за начинаещи',  'yoana',     'Добро темпо. От следващата седмица увеличи лег пресата с 5 кг.', 6),
    ('Бутане, дърпане, крака',  NULL,        'Румънската тяга е с почти прави крака и изправен гръб.', 22),
    ('Бутане, дърпане, крака',  'martin',    'Спи поне седем часа преди тренировката за крака.', 9),
    ('Седалище и крака',        'kristina',  'Задръж за секунда горе при повдигането на таза.', 12),
    ('Вкъщи с дъмбели',         NULL,        'Когато дъмбелите станат леки, спускай за три секунди.', 15),
    ('Подготовка за 5 км',      'desislava', 'Следващата седмица опитай без ходене между второто и третото бягане.', 4),
    ('Сила с основни движения', NULL,        'Последната серия трябва да е тежка, но без загуба на техника.', 25),
    ('Сила с основни движения', 'stefan',    'Намали тягата с 10 кг за една седмица и после продължи.', 3)
) AS c (program, login, text, days)
JOIN "Programs" g ON g."Name" = c.program
JOIN "AspNetUsers" u ON u."Id" = g."UserId" AND u."Email" IN ('trainer@plate.local', 'ivan@plate.local')
LEFT JOIN demo_ids p ON p.login = c.login
LEFT JOIN "ProgramAssignments" a ON a."ProgramId" = g."Id" AND a."UserId" = p.id;

COMMIT;
