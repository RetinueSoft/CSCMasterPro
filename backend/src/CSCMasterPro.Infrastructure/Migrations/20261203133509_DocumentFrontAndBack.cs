using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSCMasterPro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DocumentFrontAndBack : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "FrontAndBack",
                table: "ServiceDocuments",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Two-sided cards already copied in from the starting drafts.
            migrationBuilder.Sql(
                "UPDATE \"ServiceDocuments\" SET \"FrontAndBack\" = TRUE WHERE \"Key\" IN ('aadhaar', 'ration_card');");
            migrationBuilder.Sql(
                "UPDATE \"ServiceDocuments\" SET \"Note\" = 'Or the e-Aadhaar print' " +
                "WHERE \"Key\" = 'aadhaar' AND \"Note\" = 'Front and back, or e-Aadhaar';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FrontAndBack",
                table: "ServiceDocuments");
        }
    }
}
