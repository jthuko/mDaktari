using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MDaktari.Api.Coverage.Migrations
{
    /// <inheritdoc />
    public partial class DoctorConsultationPrices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "ConsultationMinor",
                table: "Visits",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsVirtual",
                table: "Visits",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "TotalMinor",
                table: "Visits",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "TravelMinor",
                table: "Visits",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsVirtual",
                table: "BookingConversation",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "QuotedRevision",
                table: "BookingConversation",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "DoctorPricing",
                columns: table => new
                {
                    DoctorId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    Revision = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    HomeEnabled = table.Column<bool>(type: "bit", nullable: false),
                    VirtualEnabled = table.Column<bool>(type: "bit", nullable: false),
                    HomeMinor = table.Column<long>(type: "bigint", nullable: true),
                    VirtualMinor = table.Column<long>(type: "bigint", nullable: true),
                    TravelMinor = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DoctorPricing", x => x.DoctorId);
                    table.ForeignKey(
                        name: "FK_DoctorPricing_AspNetUsers_DoctorId",
                        column: x => x.DoctorId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DoctorPricing");

            migrationBuilder.DropColumn(
                name: "ConsultationMinor",
                table: "Visits");

            migrationBuilder.DropColumn(
                name: "IsVirtual",
                table: "Visits");

            migrationBuilder.DropColumn(
                name: "TotalMinor",
                table: "Visits");

            migrationBuilder.DropColumn(
                name: "TravelMinor",
                table: "Visits");

            migrationBuilder.DropColumn(
                name: "IsVirtual",
                table: "BookingConversation");

            migrationBuilder.DropColumn(
                name: "QuotedRevision",
                table: "BookingConversation");
        }
    }
}
