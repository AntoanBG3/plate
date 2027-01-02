using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Plate.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class FeatureSwitches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "HiddenFeatures",
                table: "Profiles",
                type: "integer",
                nullable: false,
                defaultValue: 2);

            migrationBuilder.Sql("""
                UPDATE "Profiles" SET "HiddenFeatures" =
                    CASE WHEN "ShowWorkoutsOnToday" THEN 0 ELSE 1 END |
                    CASE WHEN "TrackRpe" THEN 0 ELSE 2 END |
                    CASE WHEN "WeeklySummaryEnabled" THEN 0 ELSE 4 END;
                """);

            migrationBuilder.DropColumn(
                name: "ShowWorkoutsOnToday",
                table: "Profiles");

            migrationBuilder.DropColumn(
                name: "TrackRpe",
                table: "Profiles");

            migrationBuilder.DropColumn(
                name: "WeeklySummaryEnabled",
                table: "Profiles");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ShowWorkoutsOnToday",
                table: "Profiles",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "TrackRpe",
                table: "Profiles",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "WeeklySummaryEnabled",
                table: "Profiles",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.Sql("""
                UPDATE "Profiles" SET "ShowWorkoutsOnToday" = ("HiddenFeatures" & 1) = 0,
                    "TrackRpe" = ("HiddenFeatures" & 2) = 0,
                    "WeeklySummaryEnabled" = ("HiddenFeatures" & 4) = 0;
                """);

            migrationBuilder.DropColumn(
                name: "HiddenFeatures",
                table: "Profiles");
        }
    }
}
