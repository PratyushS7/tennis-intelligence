using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TennisIntelligence.Migrations
{
    /// <inheritdoc />
    public partial class PlayerAccounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_GoalCheckIns_DevelopmentGoals_GoalId",
                table: "GoalCheckIns");

            migrationBuilder.DropForeignKey(
                name: "FK_GoalCheckIns_Sessions_SessionId",
                table: "GoalCheckIns");

            migrationBuilder.DropForeignKey(
                name: "FK_Sessions_DevelopmentGoals_SkippedGoalId",
                table: "Sessions");

            migrationBuilder.DropIndex(
                name: "IX_Sessions_SkippedGoalId",
                table: "Sessions");

            migrationBuilder.DropIndex(
                name: "IX_GoalCheckIns_SessionId",
                table: "GoalCheckIns");

            // Only pre-migration rows belong to the owner by default.
            var ownerId = new Guid("00000000-0000-0000-0000-000000000001");
            foreach (var table in new[] { "Sessions", "InteractionLogs", "GoalCheckIns", "DevelopmentGoals", "CoachChatEntries" })
            {
                migrationBuilder.AddColumn<Guid>("PlayerId", table, type: "uuid", nullable: false, defaultValue: ownerId);
                migrationBuilder.Sql($"ALTER TABLE \"{table}\" ALTER COLUMN \"PlayerId\" DROP DEFAULT");
            }

            migrationBuilder.AddUniqueConstraint(
                name: "AK_Sessions_PlayerId_Id",
                table: "Sessions",
                columns: new[] { "PlayerId", "Id" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_DevelopmentGoals_PlayerId_Id",
                table: "DevelopmentGoals",
                columns: new[] { "PlayerId", "Id" });

            migrationBuilder.CreateTable(
                name: "Invitations",
                columns: table => new
                {
                    Digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Invitations", x => x.Digest);
                });

            migrationBuilder.CreateTable(
                name: "Players",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Username = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    PasswordHash = table.Column<string>(type: "text", nullable: true),
                    Level = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                    SessionsPerWeek = table.Column<int>(type: "integer", nullable: true),
                    PracticeStyle = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Players", x => x.Id);
                });

            migrationBuilder.InsertData(
                table: "Players",
                columns: new[] { "Id", "Level", "PasswordHash", "PracticeStyle", "SessionsPerWeek", "Username" },
                values: new object[] { ownerId, null, null, null, null, "owner" });

            migrationBuilder.CreateIndex(
                name: "IX_Sessions_PlayerId_SkippedGoalId",
                table: "Sessions",
                columns: new[] { "PlayerId", "SkippedGoalId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Sessions_OwnerWorkout",
                table: "Sessions",
                sql: "\"ExternalWorkoutId\" IS NULL OR \"PlayerId\" = '00000000-0000-0000-0000-000000000001'");

            migrationBuilder.CreateIndex(
                name: "IX_InteractionLogs_PlayerId",
                table: "InteractionLogs",
                column: "PlayerId");

            migrationBuilder.CreateIndex(
                name: "IX_GoalCheckIns_PlayerId_GoalId",
                table: "GoalCheckIns",
                columns: new[] { "PlayerId", "GoalId" });

            migrationBuilder.CreateIndex(
                name: "IX_GoalCheckIns_PlayerId_SessionId",
                table: "GoalCheckIns",
                columns: new[] { "PlayerId", "SessionId" });

            migrationBuilder.CreateIndex(
                name: "IX_CoachChatEntries_PlayerId",
                table: "CoachChatEntries",
                column: "PlayerId");

            migrationBuilder.CreateIndex(
                name: "IX_Players_Username",
                table: "Players",
                column: "Username",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_CoachChatEntries_Players_PlayerId",
                table: "CoachChatEntries",
                column: "PlayerId",
                principalTable: "Players",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_DevelopmentGoals_Players_PlayerId",
                table: "DevelopmentGoals",
                column: "PlayerId",
                principalTable: "Players",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_GoalCheckIns_DevelopmentGoals_PlayerId_GoalId",
                table: "GoalCheckIns",
                columns: new[] { "PlayerId", "GoalId" },
                principalTable: "DevelopmentGoals",
                principalColumns: new[] { "PlayerId", "Id" },
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_GoalCheckIns_Players_PlayerId",
                table: "GoalCheckIns",
                column: "PlayerId",
                principalTable: "Players",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_GoalCheckIns_Sessions_PlayerId_SessionId",
                table: "GoalCheckIns",
                columns: new[] { "PlayerId", "SessionId" },
                principalTable: "Sessions",
                principalColumns: new[] { "PlayerId", "Id" },
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_InteractionLogs_Players_PlayerId",
                table: "InteractionLogs",
                column: "PlayerId",
                principalTable: "Players",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Sessions_DevelopmentGoals_PlayerId_SkippedGoalId",
                table: "Sessions",
                columns: new[] { "PlayerId", "SkippedGoalId" },
                principalTable: "DevelopmentGoals",
                principalColumns: new[] { "PlayerId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Sessions_Players_PlayerId",
                table: "Sessions",
                column: "PlayerId",
                principalTable: "Players",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "Players"
                               WHERE "Id" <> '00000000-0000-0000-0000-000000000001'
                                  OR "Level" IS NOT NULL OR "SessionsPerWeek" IS NOT NULL OR "PracticeStyle" IS NOT NULL)
                       OR EXISTS (SELECT 1 FROM "Invitations") THEN
                        RAISE EXCEPTION 'Cannot downgrade without losing player accounts or merging private journals.'
                            USING ERRCODE = '23514';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_CoachChatEntries_Players_PlayerId",
                table: "CoachChatEntries");

            migrationBuilder.DropForeignKey(
                name: "FK_DevelopmentGoals_Players_PlayerId",
                table: "DevelopmentGoals");

            migrationBuilder.DropForeignKey(
                name: "FK_GoalCheckIns_DevelopmentGoals_PlayerId_GoalId",
                table: "GoalCheckIns");

            migrationBuilder.DropForeignKey(
                name: "FK_GoalCheckIns_Players_PlayerId",
                table: "GoalCheckIns");

            migrationBuilder.DropForeignKey(
                name: "FK_GoalCheckIns_Sessions_PlayerId_SessionId",
                table: "GoalCheckIns");

            migrationBuilder.DropForeignKey(
                name: "FK_InteractionLogs_Players_PlayerId",
                table: "InteractionLogs");

            migrationBuilder.DropForeignKey(
                name: "FK_Sessions_DevelopmentGoals_PlayerId_SkippedGoalId",
                table: "Sessions");

            migrationBuilder.DropForeignKey(
                name: "FK_Sessions_Players_PlayerId",
                table: "Sessions");

            migrationBuilder.DropTable(
                name: "Invitations");

            migrationBuilder.DropTable(
                name: "Players");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_Sessions_PlayerId_Id",
                table: "Sessions");

            migrationBuilder.DropIndex(
                name: "IX_Sessions_PlayerId_SkippedGoalId",
                table: "Sessions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Sessions_OwnerWorkout",
                table: "Sessions");

            migrationBuilder.DropIndex(
                name: "IX_InteractionLogs_PlayerId",
                table: "InteractionLogs");

            migrationBuilder.DropIndex(
                name: "IX_GoalCheckIns_PlayerId_GoalId",
                table: "GoalCheckIns");

            migrationBuilder.DropIndex(
                name: "IX_GoalCheckIns_PlayerId_SessionId",
                table: "GoalCheckIns");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_DevelopmentGoals_PlayerId_Id",
                table: "DevelopmentGoals");

            migrationBuilder.DropIndex(
                name: "IX_CoachChatEntries_PlayerId",
                table: "CoachChatEntries");

            migrationBuilder.DropColumn(
                name: "PlayerId",
                table: "Sessions");

            migrationBuilder.DropColumn(
                name: "PlayerId",
                table: "InteractionLogs");

            migrationBuilder.DropColumn(
                name: "PlayerId",
                table: "GoalCheckIns");

            migrationBuilder.DropColumn(
                name: "PlayerId",
                table: "DevelopmentGoals");

            migrationBuilder.DropColumn(
                name: "PlayerId",
                table: "CoachChatEntries");

            migrationBuilder.CreateIndex(
                name: "IX_Sessions_SkippedGoalId",
                table: "Sessions",
                column: "SkippedGoalId");

            migrationBuilder.CreateIndex(
                name: "IX_GoalCheckIns_SessionId",
                table: "GoalCheckIns",
                column: "SessionId");

            migrationBuilder.AddForeignKey(
                name: "FK_GoalCheckIns_DevelopmentGoals_GoalId",
                table: "GoalCheckIns",
                column: "GoalId",
                principalTable: "DevelopmentGoals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_GoalCheckIns_Sessions_SessionId",
                table: "GoalCheckIns",
                column: "SessionId",
                principalTable: "Sessions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Sessions_DevelopmentGoals_SkippedGoalId",
                table: "Sessions",
                column: "SkippedGoalId",
                principalTable: "DevelopmentGoals",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }
    }
}
