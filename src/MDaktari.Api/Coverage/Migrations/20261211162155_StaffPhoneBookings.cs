using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MDaktari.Api.Coverage.Migrations
{
    /// <inheritdoc />
    public partial class StaffPhoneBookings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Visits_PatientId_RequestKey",
                table: "Visits");

            migrationBuilder.AlterColumn<string>(
                name: "PatientId",
                table: "Visits",
                type: "nvarchar(450)",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(450)");

            migrationBuilder.CreateTable(
                name: "PhoneBookingIntake",
                columns: table => new
                {
                    VisitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CallbackNumber = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CallerAgreed = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PhoneBookingIntake", x => x.VisitId);
                    table.ForeignKey(
                        name: "FK_PhoneBookingIntake_AspNetUsers_CreatedBy",
                        column: x => x.CreatedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PhoneBookingIntake_Visits_VisitId",
                        column: x => x.VisitId,
                        principalTable: "Visits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Visits_PatientId_RequestKey",
                table: "Visits",
                columns: new[] { "PatientId", "RequestKey" },
                unique: true,
                filter: "[PatientId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Visits_RequestKey",
                table: "Visits",
                column: "RequestKey",
                unique: true,
                filter: "[SourceChannel] = 'Phone'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Visits_PhoneOwner",
                table: "Visits",
                sql: "([SourceChannel] = 'Phone' AND [PatientId] IS NULL) OR ([SourceChannel] <> 'Phone' AND [PatientId] IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_PhoneBookingIntake_CreatedBy",
                table: "PhoneBookingIntake",
                column: "CreatedBy");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PhoneBookingIntake");

            migrationBuilder.DropIndex(
                name: "IX_Visits_PatientId_RequestKey",
                table: "Visits");

            migrationBuilder.DropIndex(
                name: "IX_Visits_RequestKey",
                table: "Visits");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Visits_PhoneOwner",
                table: "Visits");

            migrationBuilder.AlterColumn<string>(
                name: "PatientId",
                table: "Visits",
                type: "nvarchar(450)",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "nvarchar(450)",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Visits_PatientId_RequestKey",
                table: "Visits",
                columns: new[] { "PatientId", "RequestKey" },
                unique: true);
        }
    }
}
