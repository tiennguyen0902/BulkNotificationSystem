using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Notification.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddDeliveryLease : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "LockedUntil",
                table: "deliveries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_deliveries_Status_LockedUntil",
                table: "deliveries",
                columns: new[] { "Status", "LockedUntil" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_deliveries_Status_LockedUntil",
                table: "deliveries");

            migrationBuilder.DropColumn(
                name: "LockedUntil",
                table: "deliveries");
        }
    }
}
