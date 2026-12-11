using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MDaktari.Api.Coverage.Migrations
{
    /// <inheritdoc />
    public partial class BookingPayments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "VisitPayment",
                columns: table => new
                {
                    VisitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Quote_TotalMinor = table.Column<long>(type: "bigint", nullable: false),
                    Quote_CommissionMinor = table.Column<long>(type: "bigint", nullable: false),
                    Quote_ClinicianMinor = table.Column<long>(type: "bigint", nullable: false),
                    Quote_Currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                    Quote_ProcessingFeePayer = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Quote_ProcessingFeeMinor = table.Column<long>(type: "bigint", nullable: false),
                    State = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VisitPayment", x => x.VisitId);
                    table.ForeignKey(
                        name: "FK_VisitPayment_Visits_VisitId",
                        column: x => x.VisitId,
                        principalTable: "Visits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PaymentLedgerEntry",
                columns: table => new
                {
                    VisitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false),
                    AmountMinor = table.Column<long>(type: "bigint", nullable: false),
                    Currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                    RecordedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentLedgerEntry", x => new { x.VisitId, x.Kind });
                    table.ForeignKey(
                        name: "FK_PaymentLedgerEntry_VisitPayment_VisitId",
                        column: x => x.VisitId,
                        principalTable: "VisitPayment",
                        principalColumn: "VisitId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SimulatedReceipt",
                columns: table => new
                {
                    VisitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Operation = table.Column<string>(type: "nvarchar(12)", maxLength: 12, nullable: false),
                    AmountMinor = table.Column<long>(type: "bigint", nullable: false),
                    Currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                    ActorId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SimulatedReceipt", x => new { x.VisitId, x.Operation });
                    table.ForeignKey(
                        name: "FK_SimulatedReceipt_VisitPayment_VisitId",
                        column: x => x.VisitId,
                        principalTable: "VisitPayment",
                        principalColumn: "VisitId",
                        onDelete: ReferentialAction.Restrict);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PaymentLedgerEntry");

            migrationBuilder.DropTable(
                name: "SimulatedReceipt");

            migrationBuilder.DropTable(
                name: "VisitPayment");
        }
    }
}
