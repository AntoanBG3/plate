using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Plate.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class SharedCatalogueEditing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "EditedAt",
                table: "FoodItems",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DescriptionBg",
                table: "Exercises",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "EditedAt",
                table: "Exercises",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NameBg",
                table: "Exercises",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SeedName",
                table: "Exercises",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            // Until now every shared exercise was one of the app's own.
            migrationBuilder.Sql("""UPDATE "Exercises" SET "SeedName" = "Name" WHERE "OwnerUserId" IS NULL""");

            migrationBuilder.CreateTable(
                name: "RemovedSeedFoods",
                columns: table => new
                {
                    Key = table.Column<string>(type: "character varying(220)", maxLength: 220, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RemovedSeedFoods", x => x.Key);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RemovedSeedFoods");

            migrationBuilder.DropColumn(
                name: "EditedAt",
                table: "FoodItems");

            migrationBuilder.DropColumn(
                name: "DescriptionBg",
                table: "Exercises");

            migrationBuilder.DropColumn(
                name: "EditedAt",
                table: "Exercises");

            migrationBuilder.DropColumn(
                name: "NameBg",
                table: "Exercises");

            migrationBuilder.DropColumn(
                name: "SeedName",
                table: "Exercises");
        }
    }
}
