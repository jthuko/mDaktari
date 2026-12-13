using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace MDaktari.Api.Coverage.Migrations
{
    /// <inheritdoc />
    public partial class VirtualPrescriptions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "AssessmentOf",
                table: "Visits",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "DocumentVisitId",
                table: "BookingMessage",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AssessmentOf",
                table: "BookingConversation",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "VirtualPrescribingUntil",
                table: "Applications",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PickupPharmacy",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Address = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Active = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PickupPharmacy", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PharmacySeat",
                columns: table => new
                {
                    UserId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    PharmacyId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    Registration = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ValidUntil = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PharmacySeat", x => x.UserId);
                    table.ForeignKey(
                        name: "FK_PharmacySeat_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_PharmacySeat_PickupPharmacy_PharmacyId",
                        column: x => x.PharmacyId,
                        principalTable: "PickupPharmacy",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Prescription",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VisitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReplacesId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    PatientId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    PrescriberId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    Prescriber = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Credential = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CredentialVersion = table.Column<byte[]>(type: "varbinary(max)", nullable: false),
                    PharmacyId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    Contents = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    DraftedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Prescription", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Prescription_PickupPharmacy_PharmacyId",
                        column: x => x.PharmacyId,
                        principalTable: "PickupPharmacy",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Prescription_Prescription_ReplacesId",
                        column: x => x.ReplacesId,
                        principalTable: "Prescription",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Prescription_Visits_VisitId",
                        column: x => x.VisitId,
                        principalTable: "Visits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PickupAccess",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PrescriptionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ConversationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    SentAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ProtectedCode = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    Sends = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PickupAccess", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PickupAccess_BookingConversation_ConversationId",
                        column: x => x.ConversationId,
                        principalTable: "BookingConversation",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_PickupAccess_Prescription_PrescriptionId",
                        column: x => x.PrescriptionId,
                        principalTable: "Prescription",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PrescriptionEvent",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PrescriptionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false),
                    ActorId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    Evidence = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PrescriptionEvent", x => x.Id);
                    table.CheckConstraint("CK_PrescriptionEvent_Units", "([Kind] = 'Dispensed' AND [Quantity] > 0) OR ([Kind] <> 'Dispensed' AND [Quantity] = 0)");
                    table.ForeignKey(
                        name: "FK_PrescriptionEvent_Prescription_PrescriptionId",
                        column: x => x.PrescriptionId,
                        principalTable: "Prescription",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "PickupPharmacy",
                columns: new[] { "Id", "Active", "Address", "Name" },
                values: new object[,]
                {
                    { "SIM-A", true, "Demo Central Road", "Demo Central Pharmacy" },
                    { "SIM-B", true, "Demo West Road", "Demo West Pharmacy" }
                });

            migrationBuilder.CreateIndex(
                name: "IX_PharmacySeat_PharmacyId",
                table: "PharmacySeat",
                column: "PharmacyId");

            migrationBuilder.CreateIndex(
                name: "IX_PickupAccess_ConversationId",
                table: "PickupAccess",
                column: "ConversationId");

            migrationBuilder.CreateIndex(
                name: "IX_PickupAccess_PrescriptionId",
                table: "PickupAccess",
                column: "PrescriptionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Prescription_PatientId",
                table: "Prescription",
                column: "PatientId");

            migrationBuilder.CreateIndex(
                name: "IX_Prescription_PharmacyId",
                table: "Prescription",
                column: "PharmacyId");

            migrationBuilder.CreateIndex(
                name: "IX_Prescription_PrescriberId",
                table: "Prescription",
                column: "PrescriberId");

            migrationBuilder.CreateIndex(
                name: "IX_Prescription_ReplacesId",
                table: "Prescription",
                column: "ReplacesId");

            migrationBuilder.CreateIndex(
                name: "IX_Prescription_VisitId",
                table: "Prescription",
                column: "VisitId");

            migrationBuilder.CreateIndex(
                name: "IX_PrescriptionEvent_PrescriptionId",
                table: "PrescriptionEvent",
                column: "PrescriptionId",
                unique: true,
                filter: "[Kind] = 'Issued'");

            // The simulator only inserts a new version or an audit event. Reject in-place edits even outside EF.
            migrationBuilder.Sql("""
                CREATE TRIGGER [TR_Prescription_AppendOnly] ON [Prescription] AFTER UPDATE, DELETE AS
                BEGIN
                    THROW 51001, 'Prescription versions are immutable.', 1;
                END
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER [TR_PrescriptionEvent_AppendOnly] ON [PrescriptionEvent] AFTER UPDATE, DELETE AS
                BEGIN
                    THROW 51002, 'Prescription events are immutable.', 1;
                END
                """);

            migrationBuilder.CreateIndex(
                name: "IX_PrescriptionEvent_PrescriptionId_RequestId",
                table: "PrescriptionEvent",
                columns: new[] { "PrescriptionId", "RequestId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PharmacySeat");

            migrationBuilder.DropTable(
                name: "PickupAccess");

            migrationBuilder.DropTable(
                name: "PrescriptionEvent");

            migrationBuilder.DropTable(
                name: "Prescription");

            migrationBuilder.DropTable(
                name: "PickupPharmacy");

            migrationBuilder.DropColumn(
                name: "AssessmentOf",
                table: "Visits");

            migrationBuilder.DropColumn(
                name: "DocumentVisitId",
                table: "BookingMessage");

            migrationBuilder.DropColumn(
                name: "AssessmentOf",
                table: "BookingConversation");

            migrationBuilder.DropColumn(
                name: "VirtualPrescribingUntil",
                table: "Applications");
        }
    }
}
