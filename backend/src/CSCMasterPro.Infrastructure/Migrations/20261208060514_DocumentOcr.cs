using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSCMasterPro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DocumentOcr : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Ocr",
                table: "ServiceDocuments",
                type: "boolean",
                nullable: false,
                defaultValue: false);
            // Read as before: the ID cards the app reads (DocumentReading.ByDefault); the rest are kept as pictures.
            migrationBuilder.Sql(
                "UPDATE \"ServiceDocuments\" SET \"Ocr\" = TRUE WHERE lower(\"Key\") LIKE '%aadhaar%' OR lower(\"Key\") LIKE '%ration%' " +
                "OR lower(\"Key\") LIKE '%voter%' OR lower(\"Key\") LIKE '%epic%' OR lower(\"Key\") = 'pan' OR lower(\"Key\") LIKE 'pan\\_%' " +
                "OR lower(\"Key\") LIKE '%\\_pan' OR lower(\"Key\") LIKE '%pan\\_card%';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Ocr",
                table: "ServiceDocuments");
        }
    }
}
