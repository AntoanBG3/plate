using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Plate.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class ExerciseLoads : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "RepsRight",
                table: "Sets",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "BodyweightKg",
                table: "SessionExercises",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "BodyweightShare",
                table: "SessionExercises",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DumbbellLoad",
                table: "SessionExercises",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "IsAssisted",
                table: "SessionExercises",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsUnilateral",
                table: "SessionExercises",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "DumbbellLoad",
                table: "ExerciseSettings",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "BodyweightShare",
                table: "Exercises",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DumbbellLoad",
                table: "Exercises",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "IsAssisted",
                table: "Exercises",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsUnilateral",
                table: "Exercises",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.Sql("""
                UPDATE "Exercises" SET
                    "BodyweightShare" = CASE
                        WHEN "Name" IN ('Pull-up','Neutral-grip pull-up','Chin-up','Dip','Hanging leg raise','Hanging knee raise','Assisted pull-up','Assisted dip') THEN 1
                        WHEN "Name" = 'Push-up' THEN 0.64 END,
                    "IsAssisted" = "Name" IN ('Assisted pull-up','Assisted dip'),
                    "IsUnilateral" = "Name" IN ('Bulgarian split squat','Dumbbell row','Concentration curl','Dumbbell lunge',
                        'Cable hip abduction','Triceps kickback','Cable lateral raise','Bayesian curl'),
                    "DumbbellLoad" = CASE WHEN "Equipment" = 'Dumbbell' AND "Name" NOT IN ('Dumbbell row','Concentration curl',
                        'Triceps kickback','Goblet squat','Overhead dumbbell triceps extension','Dumbbell pullover') THEN 1 ELSE 0 END
                WHERE "OwnerUserId" IS NULL;

                UPDATE "SessionExercises" x SET
                    "BodyweightShare" = e."BodyweightShare", "IsAssisted" = e."IsAssisted",
                    "IsUnilateral" = e."IsUnilateral", "DumbbellLoad" = e."DumbbellLoad",
                    "BodyweightKg" = CASE WHEN e."BodyweightShare" IS NOT NULL THEN (
                        SELECT b."WeightKg" FROM "Bodyweights" b
                        WHERE b."UserId" = s."UserId" AND b."Date" <=
                            (s."StartedAt" AT TIME ZONE COALESCE(p."TimeZoneId", 'Europe/Sofia'))::date
                        ORDER BY b."Date" DESC LIMIT 1) END
                FROM "Exercises" e, "Sessions" s LEFT JOIN "Profiles" p ON p."UserId" = s."UserId"
                WHERE x."ExerciseId" = e."Id" AND x."SessionId" = s."Id" AND e."OwnerUserId" IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RepsRight",
                table: "Sets");

            migrationBuilder.DropColumn(
                name: "BodyweightKg",
                table: "SessionExercises");

            migrationBuilder.DropColumn(
                name: "BodyweightShare",
                table: "SessionExercises");

            migrationBuilder.DropColumn(
                name: "DumbbellLoad",
                table: "SessionExercises");

            migrationBuilder.DropColumn(
                name: "IsAssisted",
                table: "SessionExercises");

            migrationBuilder.DropColumn(
                name: "IsUnilateral",
                table: "SessionExercises");

            migrationBuilder.DropColumn(
                name: "DumbbellLoad",
                table: "ExerciseSettings");

            migrationBuilder.DropColumn(
                name: "BodyweightShare",
                table: "Exercises");

            migrationBuilder.DropColumn(
                name: "DumbbellLoad",
                table: "Exercises");

            migrationBuilder.DropColumn(
                name: "IsAssisted",
                table: "Exercises");

            migrationBuilder.DropColumn(
                name: "IsUnilateral",
                table: "Exercises");
        }
    }
}
