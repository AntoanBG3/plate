using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Plate.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPlanBeforeChange : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "CutStartedOnBefore",
                table: "Profiles",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GoalBeforeChange",
                table: "Profiles",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "GoalChangedOnBefore",
                table: "Profiles",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "RateBeforeChange",
                table: "Profiles",
                type: "numeric(4,2)",
                precision: 4,
                scale: 2,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CutStartedOnBefore",
                table: "Profiles");

            migrationBuilder.DropColumn(
                name: "GoalBeforeChange",
                table: "Profiles");

            migrationBuilder.DropColumn(
                name: "GoalChangedOnBefore",
                table: "Profiles");

            migrationBuilder.DropColumn(
                name: "RateBeforeChange",
                table: "Profiles");
        }
    }
}
