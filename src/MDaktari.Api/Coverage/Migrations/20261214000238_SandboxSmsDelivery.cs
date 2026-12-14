using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MDaktari.Api.Coverage.Migrations
{
    /// <inheritdoc />
    public partial class SandboxSmsDelivery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Attempts",
                table: "BookingMessage",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "DeliveryState",
                table: "BookingMessage",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NextAttempt",
                table: "BookingMessage",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProviderId",
                table: "BookingMessage",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SandboxCode",
                table: "BookingMessage",
                type: "nvarchar(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Sandbox",
                table: "BookingConversation",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_BookingMessage_ProviderId",
                table: "BookingMessage",
                column: "ProviderId",
                unique: true,
                filter: "[ProviderId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_BookingMessage_SandboxCode_DeliveryState_NextAttempt",
                table: "BookingMessage",
                columns: new[] { "SandboxCode", "DeliveryState", "NextAttempt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_BookingMessage_ProviderId",
                table: "BookingMessage");

            migrationBuilder.DropIndex(
                name: "IX_BookingMessage_SandboxCode_DeliveryState_NextAttempt",
                table: "BookingMessage");

            migrationBuilder.DropColumn(
                name: "Attempts",
                table: "BookingMessage");

            migrationBuilder.DropColumn(
                name: "DeliveryState",
                table: "BookingMessage");

            migrationBuilder.DropColumn(
                name: "NextAttempt",
                table: "BookingMessage");

            migrationBuilder.DropColumn(
                name: "ProviderId",
                table: "BookingMessage");

            migrationBuilder.DropColumn(
                name: "SandboxCode",
                table: "BookingMessage");

            migrationBuilder.DropColumn(
                name: "Sandbox",
                table: "BookingConversation");
        }
    }
}
