using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Skoleoverblikket.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Repair_Copied_Schema_TimeSlots : Migration
    {
        /// <summary>
        /// Copying a schema used to leave its lessons on the time slots of the schema or class it was copied from.
        /// Moves them to the slot with the same times among those their schema uses: its own, else the class's,
        /// else the school's. A lesson with no such slot, or whose cell is taken, stays as it is and is listed in a warning.
        /// </summary>
        public const string RepairSql = """
            WITH misplaced AS (
                SELECT l."Id", l."SchemaId", l."Weekday", s."TenantId", s."ClassId", t."StartTime", t."EndTime",
                       CASE WHEN EXISTS (SELECT 1 FROM "TimeSlots" o WHERE o."SchemaId" = s."Id") THEN 'schema'
                            WHEN EXISTS (SELECT 1 FROM "TimeSlots" o WHERE o."SchemaId" IS NULL AND o."ClassId" = s."ClassId") THEN 'class'
                            ELSE 'school' END AS "Level"
                FROM "SchemaSlots" l
                JOIN "Schemas" s ON s."Id" = l."SchemaId"
                JOIN "TimeSlots" t ON t."Id" = l."TimeSlotId"
                WHERE t."SchemaId" <> s."Id" OR (t."SchemaId" IS NULL AND t."ClassId" <> s."ClassId")
            ),
            matched AS (
                SELECT DISTINCT ON (m."SchemaId", m."Weekday", n."Id") m."Id" AS "LessonId", n."Id" AS "TimeSlotId"
                FROM misplaced m
                JOIN "TimeSlots" n
                    ON n."TenantId" = m."TenantId" AND n."StartTime" = m."StartTime" AND n."EndTime" = m."EndTime" AND NOT n."IsBreak"
                    AND CASE m."Level"
                            WHEN 'schema' THEN n."SchemaId" = m."SchemaId"
                            WHEN 'class' THEN n."SchemaId" IS NULL AND n."ClassId" = m."ClassId"
                            ELSE n."SchemaId" IS NULL AND n."ClassId" IS NULL
                        END
                WHERE NOT EXISTS (
                    SELECT 1 FROM "SchemaSlots" taken
                    WHERE taken."SchemaId" = m."SchemaId" AND taken."TimeSlotId" = n."Id" AND taken."Weekday" = m."Weekday")
                ORDER BY m."SchemaId", m."Weekday", n."Id", m."Id"
            )
            UPDATE "SchemaSlots" l
            SET "TimeSlotId" = matched."TimeSlotId"
            FROM matched
            WHERE l."Id" = matched."LessonId";

            DO $report$
            DECLARE
                unmatched text;
            BEGIN
                SELECT string_agg(l."Id"::text, ', ')
                INTO unmatched
                FROM "SchemaSlots" l
                JOIN "Schemas" s ON s."Id" = l."SchemaId"
                JOIN "TimeSlots" t ON t."Id" = l."TimeSlotId"
                WHERE t."SchemaId" <> s."Id" OR (t."SchemaId" IS NULL AND t."ClassId" <> s."ClassId");

                IF unmatched IS NOT NULL THEN
                    RAISE WARNING 'SchemaSlots on another schema''s or class''s time slot, with no free match: %', unmatched;
                END IF;
            END
            $report$;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_TimeSlots_Classes_ClassId",
                table: "TimeSlots");

            migrationBuilder.DropForeignKey(
                name: "FK_TimeSlots_Schemas_SchemaId",
                table: "TimeSlots");

            migrationBuilder.AddForeignKey(
                name: "FK_TimeSlots_Classes_ClassId",
                table: "TimeSlots",
                column: "ClassId",
                principalTable: "Classes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_TimeSlots_Schemas_SchemaId",
                table: "TimeSlots",
                column: "SchemaId",
                principalTable: "Schemas",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.Sql(RepairSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_TimeSlots_Classes_ClassId",
                table: "TimeSlots");

            migrationBuilder.DropForeignKey(
                name: "FK_TimeSlots_Schemas_SchemaId",
                table: "TimeSlots");

            migrationBuilder.AddForeignKey(
                name: "FK_TimeSlots_Classes_ClassId",
                table: "TimeSlots",
                column: "ClassId",
                principalTable: "Classes",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_TimeSlots_Schemas_SchemaId",
                table: "TimeSlots",
                column: "SchemaId",
                principalTable: "Schemas",
                principalColumn: "Id");
        }
    }
}
