using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Plate.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddGoalChangedOn : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "GoalChangedOn",
                table: "Profiles",
                type: "date",
                nullable: true);

            // When these goals were chosen isn't known, so the weeks before today aren't held against them (SPEC 5.13).
            // A cut has CutStartedOn for that.
            migrationBuilder.Sql("""UPDATE "Profiles" SET "GoalChangedOn" = CURRENT_DATE WHERE "Goal" <> 'Cut';""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "GoalChangedOn",
                table: "Profiles");
        }
    }
}
