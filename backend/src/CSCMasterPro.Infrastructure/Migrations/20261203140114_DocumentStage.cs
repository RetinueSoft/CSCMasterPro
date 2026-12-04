using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSCMasterPro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DocumentStage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Stage",
                table: "ServiceDocuments",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "start");
        
            // Self declarations are signed after the form is filled: asked just before payment.
            migrationBuilder.Sql(
                "UPDATE \"ServiceDocuments\" SET \"Stage\" = 'before_payment' WHERE \"Key\" = 'self_declaration';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Stage",
                table: "ServiceDocuments");
        }
    }
}
