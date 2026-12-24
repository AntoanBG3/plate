using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Plate.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddFoodCategory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Category",
                table: "FoodItems",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            // A recipe is always a dish (SPEC 6.8). The seeds fill in the shared foods.
            migrationBuilder.Sql("""UPDATE "FoodItems" SET "Category" = 'Dishes' WHERE "Source" = 'Recipe';""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Category",
                table: "FoodItems");
        }
    }
}
