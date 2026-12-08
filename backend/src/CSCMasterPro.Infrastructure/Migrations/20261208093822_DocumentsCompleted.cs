using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSCMasterPro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DocumentsCompleted : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DocumentsCompletedAt",
                table: "Jobs",
                type: "timestamp with time zone",
                nullable: true);
            // Applications already past the documents step (a CAN, or further on) count as completed.
            migrationBuilder.Sql(
                "UPDATE \"Jobs\" SET \"DocumentsCompletedAt\" = \"UpdatedAt\" WHERE \"CanNumber\" IS NOT NULL " +
                "OR \"Status\" > 1;");   // past Draft (0) and DocumentsReady (1)
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DocumentsCompletedAt",
                table: "Jobs");
        }
    }
}
