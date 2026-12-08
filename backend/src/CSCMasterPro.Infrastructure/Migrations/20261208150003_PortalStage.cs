using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSCMasterPro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PortalStage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PortalStage",
                table: "Jobs",
                type: "integer",
                nullable: false,
                defaultValue: 0);
            // Existing applications: the stage they reached (JobStatus: 2 Filling = form submitted,
            // 3 WaitingForOperator = payment page opened after the uploads, 4 Submitted = paid).
            migrationBuilder.Sql(
                "UPDATE \"Jobs\" SET \"PortalStage\" = CASE " +
                "WHEN \"Status\" IN (4, 5, 6) THEN 4 WHEN \"Status\" = 3 THEN 3 WHEN \"Status\" = 2 THEN 2 " +
                "WHEN \"CanNumber\" IS NOT NULL THEN 1 ELSE 0 END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PortalStage",
                table: "Jobs");
        }
    }
}
