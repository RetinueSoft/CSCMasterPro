using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSCMasterPro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class NetBankingUserId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte[]>(
                name: "NetBankingUserIdEncrypted",
                table: "PaymentAccounts",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NetBankingUserIdMasked",
                table: "PaymentAccounts",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "NetBankingUserIdEncrypted",
                table: "PaymentAccounts");

            migrationBuilder.DropColumn(
                name: "NetBankingUserIdMasked",
                table: "PaymentAccounts");
        }
    }
}
