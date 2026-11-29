using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Plate.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class PreserveDietBreakAndParseHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "LastDietBreakEndedOn",
                table: "Profiles",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "LastDietBreakStartedOn",
                table: "Profiles",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ParseItemIndex",
                table: "FoodLog",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LastDietBreakEndedOn",
                table: "Profiles");

            migrationBuilder.DropColumn(
                name: "LastDietBreakStartedOn",
                table: "Profiles");

            migrationBuilder.DropColumn(
                name: "ParseItemIndex",
                table: "FoodLog");
        }
    }
}
