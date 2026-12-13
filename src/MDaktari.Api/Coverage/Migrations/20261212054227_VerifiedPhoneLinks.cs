using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MDaktari.Api.Coverage.Migrations
{
    /// <inheritdoc />
    public partial class VerifiedPhoneLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ContactPhoneNumber",
                table: "Visits",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PhoneNumber",
                table: "Profiles",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "DraftPhoneLinkId",
                table: "BookingConversation",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SenderPhone",
                table: "BookingConversation",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "LinkedTextVisit",
                columns: table => new
                {
                    VisitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ConversationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PhoneLinkId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LinkedTextVisit", x => x.VisitId);
                    table.ForeignKey(
                        name: "FK_LinkedTextVisit_BookingConversation_ConversationId",
                        column: x => x.ConversationId,
                        principalTable: "BookingConversation",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_LinkedTextVisit_Visits_VisitId",
                        column: x => x.VisitId,
                        principalTable: "Visits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PhoneVerification",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PatientId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    Number = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    ExpectedLinkId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ProtectedCode = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: true),
                    IssuedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Attempts = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PhoneVerification", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PhoneVerification_AspNetUsers_PatientId",
                        column: x => x.PatientId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "VerifiedPhoneLink",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PatientId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    Number = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    VerifiedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VerifiedPhoneLink", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VerifiedPhoneLink_AspNetUsers_PatientId",
                        column: x => x.PatientId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LinkedTextVisit_ConversationId",
                table: "LinkedTextVisit",
                column: "ConversationId");

            migrationBuilder.CreateIndex(
                name: "IX_PhoneVerification_Number_IssuedAt",
                table: "PhoneVerification",
                columns: new[] { "Number", "IssuedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PhoneVerification_PatientId_IssuedAt",
                table: "PhoneVerification",
                columns: new[] { "PatientId", "IssuedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_VerifiedPhoneLink_Number",
                table: "VerifiedPhoneLink",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_VerifiedPhoneLink_PatientId",
                table: "VerifiedPhoneLink",
                column: "PatientId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LinkedTextVisit");

            migrationBuilder.DropTable(
                name: "PhoneVerification");

            migrationBuilder.DropTable(
                name: "VerifiedPhoneLink");

            migrationBuilder.DropColumn(
                name: "ContactPhoneNumber",
                table: "Visits");

            migrationBuilder.DropColumn(
                name: "PhoneNumber",
                table: "Profiles");

            migrationBuilder.DropColumn(
                name: "DraftPhoneLinkId",
                table: "BookingConversation");

            migrationBuilder.DropColumn(
                name: "SenderPhone",
                table: "BookingConversation");
        }
    }
}
