using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TennisIntelligence.Migrations
{
    /// <inheritdoc />
    public partial class SessionFeedbackProvenance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<int>(
                name: "EnergyLevel",
                table: "Sessions",
                type: "integer",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AddColumn<int>(
                name: "EnergyLevelSource",
                table: "Sessions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "SessionTypeSource",
                table: "Sessions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Only 5 and Practice were synthesized by the historical writers; raw values stay intact.
            migrationBuilder.Sql("""
                UPDATE "Sessions"
                SET "EnergyLevelSource" = CASE
                        WHEN "EnergyLevel" IS NULL THEN 0
                        WHEN "EnergyLevel" = 5 THEN 2
                        ELSE 1 END,
                    "SessionTypeSource" = CASE
                        WHEN NULLIF(BTRIM("SessionType"), '') IS NULL THEN 0
                        WHEN "SessionType" = 'Practice' THEN 2
                        ELSE 1 END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM "Sessions"
                        WHERE "EnergyLevel" IS NULL OR "EnergyLevel" = 5
                           OR "EnergyLevelSource" <> 1
                           OR "SessionType" = 'Practice'
                           OR ("SessionType" IS NOT NULL AND "SessionTypeSource" <> 1)
                    ) THEN
                        RAISE EXCEPTION 'Cannot downgrade without losing unknown or ambiguous feedback provenance.'
                            USING ERRCODE = '23514';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropColumn(
                name: "EnergyLevelSource",
                table: "Sessions");

            migrationBuilder.DropColumn(
                name: "SessionTypeSource",
                table: "Sessions");

            migrationBuilder.AlterColumn<int>(
                name: "EnergyLevel",
                table: "Sessions",
                type: "integer",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);
        }
    }
}
