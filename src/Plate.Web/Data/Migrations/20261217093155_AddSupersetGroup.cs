using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Plate.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSupersetGroup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "SupersetGroup",
                table: "TemplateExercises",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SupersetGroup",
                table: "SessionExercises",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SupersetGroup",
                table: "TemplateExercises");

            migrationBuilder.DropColumn(
                name: "SupersetGroup",
                table: "SessionExercises");
        }
    }
}
