using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Plate.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddFoodItemsVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TABLE "FoodItemsVersion" ("Version" bigint NOT NULL);
                INSERT INTO "FoodItemsVersion" VALUES (1);
                CREATE FUNCTION food_items_changed() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    UPDATE "FoodItemsVersion" SET "Version" = "Version" + 1;
                    RETURN NULL;
                END;
                $$;
                CREATE TRIGGER food_items_changed
                    AFTER INSERT OR UPDATE OR DELETE OR TRUNCATE ON "FoodItems"
                    FOR EACH STATEMENT EXECUTE FUNCTION food_items_changed();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS food_items_changed ON "FoodItems";
                DROP FUNCTION IF EXISTS food_items_changed();
                DROP TABLE IF EXISTS "FoodItemsVersion";
                """);
        }
    }
}
