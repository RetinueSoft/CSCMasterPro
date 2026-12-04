using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSCMasterPro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ApplicationCan : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CanNumber",
                table: "Jobs",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CanNumber",
                table: "Jobs");
        }
    }
}
