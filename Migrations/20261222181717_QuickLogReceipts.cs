using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TennisIntelligence.Migrations
{
    /// <inheritdoc />
    public partial class QuickLogReceipts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "QuickLogId",
                table: "Sessions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "QuickLogReceipts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PlayerId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuickLogReceipts", x => new { x.PlayerId, x.Id });
                    table.ForeignKey(
                        name: "FK_QuickLogReceipts_Players_PlayerId",
                        column: x => x.PlayerId,
                        principalTable: "Players",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Sessions_PlayerId_QuickLogId",
                table: "Sessions",
                columns: new[] { "PlayerId", "QuickLogId" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Sessions_QuickLogReceipts_PlayerId_QuickLogId",
                table: "Sessions",
                columns: new[] { "PlayerId", "QuickLogId" },
                principalTable: "QuickLogReceipts",
                principalColumns: new[] { "PlayerId", "Id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE "QuickLogReceipts" IN ACCESS EXCLUSIVE MODE;
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "QuickLogReceipts") THEN
                        RAISE EXCEPTION 'Cannot discard Quick log receipts and allow previously saved forms to run again.'
                            USING ERRCODE = '23514';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_Sessions_QuickLogReceipts_PlayerId_QuickLogId",
                table: "Sessions");

            migrationBuilder.DropTable(
                name: "QuickLogReceipts");

            migrationBuilder.DropIndex(
                name: "IX_Sessions_PlayerId_QuickLogId",
                table: "Sessions");

            migrationBuilder.DropColumn(
                name: "QuickLogId",
                table: "Sessions");
        }
    }
}
