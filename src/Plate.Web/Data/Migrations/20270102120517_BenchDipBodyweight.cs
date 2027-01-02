using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Plate.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class BenchDipBodyweight : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Bench dips counted as 0 kg of bodyweight. Workouts already logged follow, with the weigh-in of their day,
            // so that volume, records and Last time compare like with like.
            migrationBuilder.Sql("""
                UPDATE "Exercises" SET "BodyweightShare" = 0.65
                WHERE "OwnerUserId" IS NULL AND "Name" = 'Bench dip';

                UPDATE "SessionExercises" x SET
                    "BodyweightShare" = e."BodyweightShare",
                    "BodyweightKg" = (
                        SELECT b."WeightKg" FROM "Bodyweights" b
                        WHERE b."UserId" = s."UserId" AND b."Date" <=
                            (s."StartedAt" AT TIME ZONE COALESCE(p."TimeZoneId", 'Europe/Sofia'))::date
                        ORDER BY b."Date" DESC LIMIT 1)
                FROM "Exercises" e, "Sessions" s LEFT JOIN "Profiles" p ON p."UserId" = s."UserId"
                WHERE x."ExerciseId" = e."Id" AND x."SessionId" = s."Id" AND e."OwnerUserId" IS NULL AND e."Name" = 'Bench dip';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE "SessionExercises" x SET "BodyweightShare" = NULL, "BodyweightKg" = NULL
                FROM "Exercises" e
                WHERE x."ExerciseId" = e."Id" AND e."OwnerUserId" IS NULL AND e."Name" = 'Bench dip';

                UPDATE "Exercises" SET "BodyweightShare" = NULL
                WHERE "OwnerUserId" IS NULL AND "Name" = 'Bench dip';
                """);
        }
    }
}
