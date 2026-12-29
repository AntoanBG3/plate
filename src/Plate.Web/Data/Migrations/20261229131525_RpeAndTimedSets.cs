using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Plate.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class RpeAndTimedSets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Seconds",
                table: "Sets",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsTimed",
                table: "SessionExercises",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "TrackRpe",
                table: "Profiles",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsTimed",
                table: "Exercises",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // The shared library is only added to, never updated, by the seeding at startup. Sets and workouts logged
            // before this keep the repetitions they were entered as.
            migrationBuilder.Sql("""UPDATE "Exercises" SET "IsTimed" = TRUE WHERE "OwnerUserId" IS NULL AND "Name" IN ('Plank', 'Side plank');""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Seconds",
                table: "Sets");

            migrationBuilder.DropColumn(
                name: "IsTimed",
                table: "SessionExercises");

            migrationBuilder.DropColumn(
                name: "TrackRpe",
                table: "Profiles");

            migrationBuilder.DropColumn(
                name: "IsTimed",
                table: "Exercises");
        }
    }
}
