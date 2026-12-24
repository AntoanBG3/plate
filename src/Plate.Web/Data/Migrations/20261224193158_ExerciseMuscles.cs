using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Plate.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class ExerciseMuscles : Migration
    {
        private const string Muscles =
            "ARRAY['Chest','Back','Shoulders','Biceps','Triceps','Forearms','Quads','Hamstrings','Glutes','Calves','Abs']";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ExerciseMuscles",
                columns: table => new
                {
                    ExerciseId = table.Column<int>(type: "integer", nullable: false),
                    Muscle = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExerciseMuscles", x => new { x.ExerciseId, x.Muscle });
                    table.ForeignKey(
                        name: "FK_ExerciseMuscles_Exercises_ExerciseId",
                        column: x => x.ExerciseId,
                        principalTable: "Exercises",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            // The array held the numbers of the muscles, from 0; the table has their names, like PrimaryMuscle.
            migrationBuilder.Sql($"""
                INSERT INTO "ExerciseMuscles" ("ExerciseId", "Muscle")
                SELECT DISTINCT e."Id", ({Muscles})[m + 1]
                FROM "Exercises" e CROSS JOIN LATERAL unnest(e."SecondaryMuscles") AS m;
                """);

            migrationBuilder.DropColumn(
                name: "SecondaryMuscles",
                table: "Exercises");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int[]>(
                name: "SecondaryMuscles",
                table: "Exercises",
                type: "integer[]",
                nullable: false,
                defaultValue: new int[0]);

            migrationBuilder.Sql($"""
                UPDATE "Exercises" e
                SET "SecondaryMuscles" = rows.numbers
                FROM (SELECT "ExerciseId", array_agg(array_position({Muscles}, "Muscle"::text) - 1 ORDER BY array_position({Muscles}, "Muscle"::text)) AS numbers
                      FROM "ExerciseMuscles" GROUP BY "ExerciseId") rows
                WHERE rows."ExerciseId" = e."Id";
                """);

            migrationBuilder.DropTable(
                name: "ExerciseMuscles");
        }
    }
}
