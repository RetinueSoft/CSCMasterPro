using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSCMasterPro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ApplicationMobile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Mobile",
                table: "Jobs",
                type: "text",
                nullable: true);
            // Existing applications: the mobile typed on their CAN registration form, if any.
            migrationBuilder.Sql(
                "UPDATE \"Jobs\" SET \"Mobile\" = (\"CanFormJson\"::json ->> 'mobile') " +
                "WHERE \"CanFormJson\" IS NOT NULL AND (\"CanFormJson\"::json ->> 'mobile') ~ '^[6-9][0-9]{9}$';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Mobile",
                table: "Jobs");
        }
    }
}
