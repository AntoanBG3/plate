using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Plate.Web.Data.Migrations
{
    /// <summary>
    /// Moves the per-exercise weight increase from template exercises to the user's exercise settings, so it follows the
    /// exercise into every template, freestyle workout and swap. Session exercises keep their own snapshot.
    /// </summary>
    public partial class MoveWeightIncrementToExerciseSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "WeightIncrementKg",
                table: "ExerciseSettings",
                type: "numeric(6,2)",
                precision: 6,
                scale: 2,
                nullable: true);

            // One value per user and exercise: a live template row before a removed one, then the newest template and
            // row. The old template field allowed up to 50 kg, so clamp into the settings limits (0.25 to 20 kg).
            migrationBuilder.Sql("""
                INSERT INTO "ExerciseSettings" ("UserId", "ExerciseId", "WeightIncrementKg")
                SELECT DISTINCT ON (t."UserId", te."ExerciseId")
                       t."UserId", te."ExerciseId", LEAST(GREATEST(te."WeightIncrementKg", 0.25), 20)
                FROM "TemplateExercises" te
                JOIN "Templates" t ON t."Id" = te."TemplateId"
                WHERE te."WeightIncrementKg" IS NOT NULL
                ORDER BY t."UserId", te."ExerciseId", (te."DeletedAt" IS NULL) DESC, t."Id" DESC, te."Id" DESC
                ON CONFLICT ("UserId", "ExerciseId") DO UPDATE SET "WeightIncrementKg" = EXCLUDED."WeightIncrementKg";
                """);

            migrationBuilder.DropColumn(
                name: "WeightIncrementKg",
                table: "TemplateExercises");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "WeightIncrementKg",
                table: "TemplateExercises",
                type: "numeric(6,2)",
                precision: 6,
                scale: 2,
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE "TemplateExercises" te
                SET "WeightIncrementKg" = s."WeightIncrementKg"
                FROM "Templates" t, "ExerciseSettings" s
                WHERE t."Id" = te."TemplateId" AND s."UserId" = t."UserId" AND s."ExerciseId" = te."ExerciseId"
                  AND s."WeightIncrementKg" IS NOT NULL;
                """);

            migrationBuilder.DropColumn(
                name: "WeightIncrementKg",
                table: "ExerciseSettings");

            migrationBuilder.Sql("""DELETE FROM "ExerciseSettings" WHERE "Note" IS NULL AND "BarWeightKg" IS NULL;""");
        }
    }
}
