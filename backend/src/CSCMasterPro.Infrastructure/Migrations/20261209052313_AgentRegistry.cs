using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSCMasterPro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AgentRegistry : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "AgentId",
                table: "CustomerDocuments",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ShopAgents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    KeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ShopKey = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    RevokedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastMachine = table.Column<string>(type: "text", nullable: true),
                    LastFolder = table.Column<string>(type: "text", nullable: true),
                    LastVersion = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShopAgents", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ShopAgents_KeyHash",
                table: "ShopAgents",
                column: "KeyHash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ShopAgents");

            migrationBuilder.DropColumn(
                name: "AgentId",
                table: "CustomerDocuments");
        }
    }
}
