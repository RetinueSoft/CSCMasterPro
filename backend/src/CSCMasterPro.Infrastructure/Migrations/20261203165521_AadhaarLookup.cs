using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSCMasterPro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AadhaarLookup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AadhaarHash",
                table: "Customers",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AadhaarHash",
                table: "CustomerDocuments",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AppSettings",
                columns: table => new
                {
                    Key = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Value = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppSettings", x => x.Key);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Customers_AadhaarHash",
                table: "Customers",
                column: "AadhaarHash");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerDocuments_AadhaarHash",
                table: "CustomerDocuments",
                column: "AadhaarHash");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AppSettings");

            migrationBuilder.DropIndex(
                name: "IX_Customers_AadhaarHash",
                table: "Customers");

            migrationBuilder.DropIndex(
                name: "IX_CustomerDocuments_AadhaarHash",
                table: "CustomerDocuments");

            migrationBuilder.DropColumn(
                name: "AadhaarHash",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "AadhaarHash",
                table: "CustomerDocuments");
        }
    }
}
