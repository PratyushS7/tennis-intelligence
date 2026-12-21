using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TennisIntelligence.Migrations
{
    /// <inheritdoc />
    public partial class PracticeFocus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "SkippedGoalId",
                table: "Sessions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastFocusedAt",
                table: "DevelopmentGoals",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Sessions_SkippedGoalId",
                table: "Sessions",
                column: "SkippedGoalId");

            migrationBuilder.AddForeignKey(
                name: "FK_Sessions_DevelopmentGoals_SkippedGoalId",
                table: "Sessions",
                column: "SkippedGoalId",
                principalTable: "DevelopmentGoals",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "Sessions" WHERE "SkippedGoalId" IS NOT NULL)
                       OR EXISTS (SELECT 1 FROM "DevelopmentGoals" WHERE "LastFocusedAt" IS NOT NULL) THEN
                        RAISE EXCEPTION 'Cannot downgrade without losing practice focus or skipped goals.'
                            USING ERRCODE = '23514';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_Sessions_DevelopmentGoals_SkippedGoalId",
                table: "Sessions");

            migrationBuilder.DropIndex(
                name: "IX_Sessions_SkippedGoalId",
                table: "Sessions");

            migrationBuilder.DropColumn(
                name: "SkippedGoalId",
                table: "Sessions");

            migrationBuilder.DropColumn(
                name: "LastFocusedAt",
                table: "DevelopmentGoals");
        }
    }
}
