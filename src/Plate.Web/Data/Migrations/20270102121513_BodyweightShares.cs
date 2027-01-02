using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Plate.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class BodyweightShares : Migration
    {
        /// <summary>
        /// Workouts already logged follow, with the weigh-in of their day, so that volume, records and Last time compare
        /// like with like.
        /// </summary>
        private const string LoggedWorkouts = """
            UPDATE "SessionExercises" x SET
                "BodyweightShare" = e."BodyweightShare",
                "BodyweightKg" = CASE WHEN e."BodyweightShare" IS NOT NULL THEN (
                    SELECT b."WeightKg" FROM "Bodyweights" b
                    WHERE b."UserId" = s."UserId" AND b."Date" <=
                        (s."StartedAt" AT TIME ZONE COALESCE(p."TimeZoneId", 'Europe/Sofia'))::date
                    ORDER BY b."Date" DESC LIMIT 1) END
            FROM "Exercises" e, "Sessions" s LEFT JOIN "Profiles" p ON p."UserId" = s."UserId"
            WHERE x."ExerciseId" = e."Id" AND x."SessionId" = s."Id" AND e."OwnerUserId" IS NULL
                AND x."BodyweightShare" IS DISTINCT FROM e."BodyweightShare";
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Library exercises done with bodyweight that counted none of it, and the hanging raises, which counted all of
            // it although only the legs move (SPEC 5.2).
            migrationBuilder.Sql("""
                UPDATE "Exercises" e SET "BodyweightShare" = v.share
                FROM (VALUES
                        ('Inverted row', 0.73),
                        ('Diamond push-up', 0.64),
                        ('Ab wheel rollout', 0.5),
                        ('Back extension', 0.68),
                        ('Glute bridge', 0.4),
                        ('Hanging leg raise', 0.32),
                        ('Hanging knee raise', 0.32),
                        ('Lying leg raise', 0.32),
                        ('Crunch', 0.3),
                        ('Russian twist', 0.1)) AS v(name, share)
                WHERE e."OwnerUserId" IS NULL AND e."Name" = v.name;
                """);
            migrationBuilder.Sql(LoggedWorkouts);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE "Exercises" e SET "BodyweightShare" = v.share
                FROM (VALUES
                        ('Inverted row', NULL::numeric),
                        ('Diamond push-up', NULL::numeric),
                        ('Ab wheel rollout', NULL::numeric),
                        ('Back extension', NULL::numeric),
                        ('Glute bridge', NULL::numeric),
                        ('Hanging leg raise', 1),
                        ('Hanging knee raise', 1),
                        ('Lying leg raise', NULL::numeric),
                        ('Crunch', NULL::numeric),
                        ('Russian twist', NULL::numeric)) AS v(name, share)
                WHERE e."OwnerUserId" IS NULL AND e."Name" = v.name;
                """);
            migrationBuilder.Sql(LoggedWorkouts);
        }
    }
}
