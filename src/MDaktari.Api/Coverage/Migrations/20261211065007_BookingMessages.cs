using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MDaktari.Api.Coverage.Migrations
{
    /// <inheritdoc />
    public partial class BookingMessages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SourceChannel",
                table: "Visits",
                type: "nvarchar(12)",
                maxLength: 12,
                nullable: false,
                defaultValue: "Web");

            migrationBuilder.CreateTable(
                name: "BookingConversation",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Channel = table.Column<string>(type: "nvarchar(12)", maxLength: 12, nullable: false),
                    Sender = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Step = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    DraftId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LatestVisitId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CountyCode = table.Column<int>(type: "int", nullable: true),
                    Profession = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    ForSomeoneElse = table.Column<bool>(type: "bit", nullable: false),
                    RecipientName = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true),
                    Town = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                    Address = table.Column<string>(type: "nvarchar(350)", maxLength: 350, nullable: true),
                    LocalStart = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: true),
                    QuotedTotalMinor = table.Column<long>(type: "bigint", nullable: true),
                    QuotedCurrency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BookingConversation", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BookingMessage",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ConversationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InboundId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Reply = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    DeliveredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BookingMessage", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BookingMessage_BookingConversation_ConversationId",
                        column: x => x.ConversationId,
                        principalTable: "BookingConversation",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BookingConversation_Channel_Sender",
                table: "BookingConversation",
                columns: new[] { "Channel", "Sender" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BookingMessage_ConversationId_InboundId",
                table: "BookingMessage",
                columns: new[] { "ConversationId", "InboundId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BookingMessage_DeliveredAt_Id",
                table: "BookingMessage",
                columns: new[] { "DeliveredAt", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BookingMessage");

            migrationBuilder.DropTable(
                name: "BookingConversation");

            migrationBuilder.DropColumn(
                name: "SourceChannel",
                table: "Visits");
        }
    }
}
