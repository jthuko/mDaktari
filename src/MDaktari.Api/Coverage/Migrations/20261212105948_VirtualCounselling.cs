using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MDaktari.Api.Coverage.Migrations
{
    /// <inheritdoc />
    public partial class VirtualCounselling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Availability_ClinicianId_CountyCode_StartsAt",
                table: "Availability");

            migrationBuilder.AlterColumn<int>(
                name: "CountyCode",
                table: "Visits",
                type: "int",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "int");

            migrationBuilder.AddColumn<Guid>(
                name: "ConversationId",
                table: "Visits",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Language",
                table: "Visits",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "LowMood",
                table: "Visits",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Referral",
                table: "Visits",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SessionLink",
                table: "Visits",
                type: "nvarchar(360)",
                maxLength: 360,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "JoinVisitId",
                table: "BookingMessage",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Language",
                table: "BookingConversation",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "LowMood",
                table: "BookingConversation",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AlterColumn<int>(
                name: "CountyCode",
                table: "Availability",
                type: "int",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "int");

            migrationBuilder.AddColumn<bool>(
                name: "DepressionCareVerified",
                table: "Applications",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "SessionLanguage",
                table: "Applications",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Visits_Counselling",
                table: "Visits",
                sql: "([Profession] <> 'Counselling' AND [CountyCode] IS NOT NULL) OR ([Profession] = 'Counselling' AND [IsVirtual] = 1 AND [CountyCode] IS NULL AND [Town] = '' AND [Address] = '' AND [TravelMinor] IS NOT NULL AND [TravelMinor] = 0)");

            migrationBuilder.CreateIndex(
                name: "IX_Availability_ClinicianId_CountyCode_StartsAt",
                table: "Availability",
                columns: new[] { "ClinicianId", "CountyCode", "StartsAt" },
                unique: true,
                filter: "[CountyCode] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Availability_ClinicianId_StartsAt",
                table: "Availability",
                columns: new[] { "ClinicianId", "StartsAt" },
                unique: true,
                filter: "[CountyCode] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Visits_Counselling",
                table: "Visits");

            migrationBuilder.DropIndex(
                name: "IX_Availability_ClinicianId_CountyCode_StartsAt",
                table: "Availability");

            migrationBuilder.DropIndex(
                name: "IX_Availability_ClinicianId_StartsAt",
                table: "Availability");

            migrationBuilder.DropColumn(
                name: "ConversationId",
                table: "Visits");

            migrationBuilder.DropColumn(
                name: "Language",
                table: "Visits");

            migrationBuilder.DropColumn(
                name: "LowMood",
                table: "Visits");

            migrationBuilder.DropColumn(
                name: "Referral",
                table: "Visits");

            migrationBuilder.DropColumn(
                name: "SessionLink",
                table: "Visits");

            migrationBuilder.DropColumn(
                name: "JoinVisitId",
                table: "BookingMessage");

            migrationBuilder.DropColumn(
                name: "Language",
                table: "BookingConversation");

            migrationBuilder.DropColumn(
                name: "LowMood",
                table: "BookingConversation");

            migrationBuilder.DropColumn(
                name: "DepressionCareVerified",
                table: "Applications");

            migrationBuilder.DropColumn(
                name: "SessionLanguage",
                table: "Applications");

            migrationBuilder.AlterColumn<int>(
                name: "CountyCode",
                table: "Visits",
                type: "int",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "int",
                oldNullable: true);

            migrationBuilder.AlterColumn<int>(
                name: "CountyCode",
                table: "Availability",
                type: "int",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "int",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Availability_ClinicianId_CountyCode_StartsAt",
                table: "Availability",
                columns: new[] { "ClinicianId", "CountyCode", "StartsAt" },
                unique: true);
        }
    }
}
