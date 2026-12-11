using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MDaktari.Api.Coverage.Migrations
{
    /// <inheritdoc />
    public partial class VisitCompletionAndDisputes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Visits_AssignedClinicianId_StartsAt",
                table: "Visits");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ClinicianConfirmedAt",
                table: "Visits",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PatientConfirmedAt",
                table: "Visits",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "VisitDisputes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VisitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OpenedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ResolvedBy = table.Column<string>(type: "nvarchar(450)", nullable: true),
                    Outcome = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    StaffReason = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VisitDisputes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VisitDisputes_AspNetUsers_ResolvedBy",
                        column: x => x.ResolvedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_VisitDisputes_Visits_VisitId",
                        column: x => x.VisitId,
                        principalTable: "Visits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "VisitEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    VisitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActorId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    ActorRole = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(35)", maxLength: 35, nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VisitEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VisitEvents_AspNetUsers_ActorId",
                        column: x => x.ActorId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_VisitEvents_Visits_VisitId",
                        column: x => x.VisitId,
                        principalTable: "Visits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "VisitReports",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VisitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReporterId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    ReporterRole = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Category = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Details = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    ReportedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VisitReports", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VisitReports_AspNetUsers_ReporterId",
                        column: x => x.ReporterId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_VisitReports_VisitDisputes_CaseId",
                        column: x => x.CaseId,
                        principalTable: "VisitDisputes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Visits_AssignedClinicianId_StartsAt",
                table: "Visits",
                columns: new[] { "AssignedClinicianId", "StartsAt" },
                unique: true,
                filter: "[AssignedClinicianId] IS NOT NULL AND [Status] <> 'Cancelled'");

            migrationBuilder.CreateIndex(
                name: "IX_VisitDisputes_ResolvedBy",
                table: "VisitDisputes",
                column: "ResolvedBy");

            migrationBuilder.CreateIndex(
                name: "IX_VisitDisputes_VisitId",
                table: "VisitDisputes",
                column: "VisitId",
                unique: true,
                filter: "[ResolvedAt] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_VisitEvents_ActorId",
                table: "VisitEvents",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_VisitEvents_VisitId",
                table: "VisitEvents",
                column: "VisitId");

            migrationBuilder.CreateIndex(
                name: "IX_VisitReports_CaseId",
                table: "VisitReports",
                column: "CaseId");

            migrationBuilder.CreateIndex(
                name: "IX_VisitReports_ReporterId",
                table: "VisitReports",
                column: "ReporterId");

            migrationBuilder.CreateIndex(
                name: "IX_VisitReports_VisitId_ReporterId_RequestKey",
                table: "VisitReports",
                columns: new[] { "VisitId", "ReporterId", "RequestKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "VisitEvents");

            migrationBuilder.DropTable(
                name: "VisitReports");

            migrationBuilder.DropTable(
                name: "VisitDisputes");

            migrationBuilder.DropIndex(
                name: "IX_Visits_AssignedClinicianId_StartsAt",
                table: "Visits");

            migrationBuilder.DropColumn(
                name: "ClinicianConfirmedAt",
                table: "Visits");

            migrationBuilder.DropColumn(
                name: "PatientConfirmedAt",
                table: "Visits");

            migrationBuilder.CreateIndex(
                name: "IX_Visits_AssignedClinicianId_StartsAt",
                table: "Visits",
                columns: new[] { "AssignedClinicianId", "StartsAt" },
                unique: true,
                filter: "[AssignedClinicianId] IS NOT NULL AND [Status] = 'Confirmed'");
        }
    }
}
