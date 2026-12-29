using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Plate.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class PushNotifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The accounts that exist get what a new one starts with (UserProfile), not zeros: every day at 7:30, once turned on.
            migrationBuilder.AddColumn<bool>(
                name: "RestAlerts",
                table: "Profiles",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "WeighInRemindedOn",
                table: "Profiles",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "WeighInReminder",
                table: "Profiles",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "WeighInReminderDays",
                table: "Profiles",
                type: "integer",
                nullable: false,
                defaultValue: 127);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "WeighInReminderTime",
                table: "Profiles",
                type: "time without time zone",
                nullable: false,
                defaultValue: new TimeOnly(7, 30, 0));

            migrationBuilder.CreateTable(
                name: "PushSubscriptions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<string>(type: "text", nullable: false),
                    Endpoint = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    P256dh = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Auth = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PushSubscriptions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PushSubscriptions_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PushSubscriptions_Endpoint",
                table: "PushSubscriptions",
                column: "Endpoint",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PushSubscriptions_UserId",
                table: "PushSubscriptions",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PushSubscriptions");

            migrationBuilder.DropColumn(
                name: "RestAlerts",
                table: "Profiles");

            migrationBuilder.DropColumn(
                name: "WeighInRemindedOn",
                table: "Profiles");

            migrationBuilder.DropColumn(
                name: "WeighInReminder",
                table: "Profiles");

            migrationBuilder.DropColumn(
                name: "WeighInReminderDays",
                table: "Profiles");

            migrationBuilder.DropColumn(
                name: "WeighInReminderTime",
                table: "Profiles");
        }
    }
}
