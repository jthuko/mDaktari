using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MDaktari.Api.Coverage.Migrations
{
    /// <inheritdoc />
    public partial class VisitTimeZones : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "TimeZoneId",
                table: "Visits",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "Africa/Nairobi");

            migrationBuilder.AddColumn<string>(
                name: "TimeZoneId",
                table: "Availability",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "Africa/Nairobi");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TimeZoneId",
                table: "Visits");

            migrationBuilder.DropColumn(
                name: "TimeZoneId",
                table: "Availability");
        }
    }
}
